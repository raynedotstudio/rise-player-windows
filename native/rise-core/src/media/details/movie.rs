//! MP4 and `QuickTime` files as a whole: what they show, and putting tags into large ones without
//! writing all of the file again.

use std::fs::File;
use std::io::Result;
use std::ops::Range;

use super::room::{bytes_at, damaged, length_of, no_room, Patches, Room};
use super::Properties;

pub(super) type Name = [u8; 4];

pub(super) const MOVIE: Name = *b"moov";
const USER_DATA: Name = *b"udta";
const META: Name = *b"meta";
pub(super) const HANDLER: Name = *b"hdlr";
const LIST: Name = *b"ilst";
/// Empty space has either name.
pub(super) const FREE: [Name; 2] = [*b"free", *b"skip"];
/// The size and the name of a box.
pub(super) const START: u64 = 8;
/// Space for later edits.
const SPACE: usize = 1024;
/// Says that the tags are of the kind iTunes made.
const ITUNES: &[u8] = b"\0\0\0\0\0\0\0\0mdirappl\0\0\0\0\0\0\0\0\0";

/// A box right in the file.
pub(super) struct Part {
    pub name: Name,
    pub whole: Range<u64>,
    pub data: u64,
    /// Whether it says that it goes on to the end of the file.
    pub is_open: bool,
}

fn number(data: &[u8]) -> u64 {
    data.iter().take(8).fold(0, |n, b| n << 8 | u64::from(*b))
}

pub(super) fn number_at(data: &[u8], at: usize, width: usize) -> u64 {
    data.get(at..at + width).map_or(0, number)
}

pub(super) fn parts(file: &mut File) -> Result<Vec<Part>> {
    let length = length_of(file)?;
    let mut all = Vec::new();
    let mut at = 0;
    while at + START <= length {
        let header = bytes_at(file, at..(at + 16).min(length))?;
        let (size, width) = match number(&header[..4]) {
            1 => (number_at(&header, 8, 8), 16),
            0 => (length - at, START),
            size => (size, START),
        };
        let end = at.saturating_add(size);
        if size < width || end > length {
            return Err(damaged("a box does not fit"));
        }
        all.push(Part {
            name: [header[4], header[5], header[6], header[7]],
            whole: at..end,
            data: at + width,
            is_open: header[..4] == [0; 4],
        });
        at = end;
    }
    Ok(all)
}

/// The boxes in some bytes.
pub(super) fn boxes(data: &[u8]) -> Option<Vec<(Name, &[u8])>> {
    let mut all = Vec::new();
    let mut rest = data;
    // A list of user data may end with a zero.
    while !rest.is_empty() && rest != [0; 4] {
        let name = rest.get(4..8)?.try_into().ok()?;
        let (size, start) = match number_at(rest, 0, 4) {
            1 => (number_at(rest, 8, 8), 16),
            0 => (rest.len() as u64, 8),
            size => (size, 8),
        };
        let size = usize::try_from(size).ok()?;
        all.push((name, rest.get(start..size)?));
        rest = &rest[size..];
    }
    Some(all)
}

pub(super) fn find<'a>(all: &[(Name, &'a [u8])], name: Name) -> Option<&'a [u8]> {
    all.iter().find(|(n, _)| *n == name).map(|(_, data)| *data)
}

pub(super) fn boxed(name: Name, data: &[u8]) -> Vec<u8> {
    let size = (data.len() as u64 + START) as u32;
    [&size.to_be_bytes(), &name[..], data].concat()
}

/// What the file shows, and whether it has sound.
pub(super) fn read(file: &mut File) -> Result<(Properties, bool)> {
    let parts = parts(file)?;
    let movie = parts.iter().find(|part| part.name == MOVIE);
    let movie = movie.ok_or_else(|| damaged("there is no movie"))?;
    let movie = bytes_at(file, movie.data..movie.whole.end)?;
    let bad = || damaged("a box does not fit");
    let mut properties = Properties::default();
    let mut has_sound = false;
    for (name, data) in boxes(&movie).ok_or_else(bad)? {
        if name == *b"mvhd" {
            let (scale, length) = match data.first() {
                Some(1) => (number_at(data, 20, 4), number_at(data, 24, 8)),
                _ => (number_at(data, 12, 4), number_at(data, 16, 4)),
            };
            properties.duration_ms = length.saturating_mul(1000).checked_div(scale).unwrap_or(0);
        } else if name == *b"trak" {
            let track = boxes(data).ok_or_else(bad)?;
            let media = find(&track, *b"mdia").and_then(boxes).unwrap_or_default();
            let kind = find(&media, HANDLER).and_then(|data| data.get(8..12));
            has_sound |= kind == Some(b"soun");
            if let (Some(b"vide"), Some(header), 0) =
                (kind, find(&track, *b"tkhd"), properties.width)
            {
                // The last two numbers, of which half is behind the point.
                let end = header.len().saturating_sub(8);
                properties.width = number_at(header, end, 2) as u32;
                properties.height = number_at(header, end + 4, 2) as u32;
            }
        }
    }
    Ok((properties, has_sound))
}

/// The movie with other tags. The list is a whole box, or empty.
fn with_tags(movie: &[u8], tags: &[u8], space: usize) -> Option<Vec<u8>> {
    let mut all = Vec::new();
    let mut user = Vec::new();
    let mut meta = None;
    for (name, data) in boxes(movie)? {
        if name != USER_DATA {
            all.extend(boxed(name, data));
            continue;
        }
        for (name, data) in boxes(data)? {
            if name == META && meta.is_none() {
                meta = Some(data);
            } else {
                user.extend(boxed(name, data));
            }
        }
    }
    // In QuickTime files it has no version.
    let meta = meta.unwrap_or(&[0; 4]);
    let has_version = meta.get(4..8) != Some(&HANDLER);
    let (version, meta) = meta.split_at_checked(if has_version { 4 } else { 0 })?;
    let mut new = version.to_vec();
    let inner = boxes(meta)?;
    if find(&inner, HANDLER).is_none() {
        new.extend(boxed(HANDLER, ITUNES));
    }
    for (name, data) in inner {
        if name != LIST && !FREE.contains(&name) {
            new.extend(boxed(name, data));
        }
    }
    new.extend(tags);
    if space > 0 {
        new.extend(boxed(FREE[0], &vec![0; space]));
    }
    user.extend(boxed(META, &new));
    all.extend(boxed(USER_DATA, &user));
    Some(all)
}

/// Replaces the tags. The pictures and the sound are not moved, as their places are in the movie.
pub(super) fn write(file: &mut File, tags: &[u8]) -> Result<()> {
    let parts = parts(file)?;
    let length = length_of(file)?;
    let place = parts.iter().position(|part| part.name == MOVIE);
    let place = place.ok_or_else(|| damaged("there is no movie"))?;
    let movie = &parts[place];
    let old = bytes_at(file, movie.data..movie.whole.end)?;
    let after = parts[place + 1..].iter();
    let after = after.take_while(|part| FREE.contains(&part.name));
    let holes = std::iter::once(movie).chain(after);
    let holes = holes.map(|part| part.whole.clone()).collect();
    // The movie has to come before its pieces, and nothing can come after what has no end.
    let is_in_pieces = parts.iter().any(|part| part.name == *b"moof");
    let is_open = parts.iter().any(|part| part.is_open && part.name != MOVIE);
    let end = (!is_in_pieces && !is_open).then_some(length);
    let mut room = Room::new(holes, START, end);
    let bad = || damaged("a box does not fit");
    let mut new = boxed(MOVIE, &with_tags(&old, tags, 0).ok_or_else(bad)?);
    if !room.has_hole_for(new.len() as u64) {
        new = boxed(MOVIE, &with_tags(&old, tags, SPACE).ok_or_else(bad)?);
    }
    let mut patches = Patches::default();
    patches.add(room.take(new.len() as u64)?, new);
    patches.length = room.end;
    for hole in room.left() {
        let size = u32::try_from(hole.end - hole.start).map_err(|_| no_room())?;
        patches.add(hole.start, [&size.to_be_bytes(), &FREE[0][..]].concat());
    }
    patches.write(file)
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;

    const DATA: &[u8] = b"pictures";

    /// A film without sound.
    fn movie() -> Vec<u8> {
        let mut about = [0; 100];
        about[12..16].copy_from_slice(&1000_u32.to_be_bytes());
        about[16..20].copy_from_slice(&2500_u32.to_be_bytes());
        let mut track = [0; 84];
        track[76..78].copy_from_slice(&640_u16.to_be_bytes());
        track[80..82].copy_from_slice(&360_u16.to_be_bytes());
        let kind = boxed(HANDLER, b"\0\0\0\0\0\0\0\0vide\0\0\0\0\0\0\0\0\0\0\0\0\0");
        let track = [boxed(*b"tkhd", &track), boxed(*b"mdia", &kind)].concat();
        let user = boxed(USER_DATA, &boxed(*b"abcd", b"kept"));
        let all = [boxed(*b"mvhd", &about), boxed(*b"trak", &track), user];
        boxed(MOVIE, &all.concat())
    }

    fn start() -> Vec<u8> {
        boxed(*b"ftyp", b"isom\0\0\0\0isom")
    }

    #[test]
    fn a_film_without_sound_is_edited() {
        let folder = Folder::new("mp4");
        let path = folder.file("a.mp4", &[start(), movie(), boxed(*b"mdat", DATA)].concat());
        write(&path, &full()).expect("written");
        let details = read(&path).expect("read");
        assert_eq!((details.title.as_str(), details.year), ("Title", 1997));
        assert_eq!((details.width, details.height), (640, 360));
        assert_eq!(details.duration_ms, 2500);
    }

    fn list(text: &str) -> Vec<u8> {
        let data = [&[0, 0, 0, 1, 0, 0, 0, 0], text.as_bytes()].concat();
        boxed(LIST, &boxed(*b"\xA9nam", &boxed(*b"data", &data)))
    }

    #[test]
    fn a_large_film_is_not_moved() {
        let folder = Folder::new("large");
        let data = boxed(*b"mdat", DATA);
        let space = |size| boxed(FREE[0], &vec![0; size]);
        let kinds = [
            [start(), movie(), data.clone(), Vec::new()],
            [start(), data.clone(), movie(), Vec::new()],
            [start(), movie(), space(4000), data.clone()],
        ];
        for (kind, parts) in kinds.iter().enumerate() {
            let old = parts.concat();
            let path = folder.file("a.mp4", &old);
            let place = |data: &[u8]| data.windows(DATA.len()).position(|d| d == DATA);
            for title in ["One", &"x".repeat(2000), "Two"] {
                let mut file = super::super::open(&path, true).expect("opens");
                super::write(&mut file, &list(title)).expect("written");
                drop(file);
                assert_eq!(read(&path).expect("read").title, title, "{kind}");
                let new = std::fs::read(&path).expect("file");
                assert_eq!(place(&new), place(&old));
                assert!(new.windows(4).any(|d| d == b"kept"));
                assert!(new.len() < old.len() + 6000);
                assert!(kind != 2 || new.len() == old.len());
            }
        }
    }

    #[test]
    fn a_film_in_pieces_only_takes_what_fits() {
        let folder = Folder::new("pieces");
        let parts = [
            start(),
            movie(),
            boxed(*b"moof", b""),
            boxed(*b"mdat", DATA),
        ];
        let path = folder.file("a.mp4", &parts.concat());
        let mut file = super::super::open(&path, true).expect("opens");
        assert!(super::write(&mut file, &list("One")).is_err());
        assert!(std::fs::read(&path).expect("file") == parts.concat());
    }

    #[test]
    fn damage_is_an_error() {
        let film = [start(), movie(), boxed(*b"mdat", DATA)].concat();
        survives_damage("a.mp4", &film);
        let edit = Edit::default();
        assert!(write(std::path::Path::new("missing.mp4"), &edit).is_err());
    }
}
