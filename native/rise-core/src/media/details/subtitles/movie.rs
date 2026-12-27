//! MP4 and `QuickTime` files say in their movie where everything is, so subtitles go to the end and
//! only the movie is written again.

use std::fs::File;
use std::io::Result;

use super::super::movie::{
    boxed, boxes, find, number_at, parts, Name, FREE, HANDLER, MOVIE, START,
};
use super::super::room::{bytes_at, damaged, length_of, no_room, Patches, Room};
use super::{long_codes, short_code, Added, Embedded, Track};

const TRACK: Name = *b"trak";
const HEADER: Name = *b"tkhd";
const MEDIA: Name = *b"mdia";
const MEDIA_HEADER: Name = *b"mdhd";
const DATA: Name = *b"mdat";
const NAME: Name = *b"name";
const USER_DATA: Name = *b"udta";
const REFERENCES: Name = *b"tref";
/// Some lines, or all of them, are shown to who has subtitles off.
const FORCED: u32 = 0xC000_0000;
/// Thousandths of a second.
const SCALE: u32 = 1000;
const NO_TURN: [u32; 9] = [0x1_0000, 0, 0, 0, 0x1_0000, 0, 0, 0, 0x4000_0000];

fn bad() -> std::io::Error {
    damaged("a box does not fit")
}

/// What a track says about itself.
struct About {
    id: u64,
    kind: Name,
    language: String,
    title: String,
    is_forced: bool,
    format: Name,
    width: u16,
    height: u16,
    /// The tracks with its chapters.
    chapters: Vec<u64>,
}

fn name_at(data: &[u8], at: usize) -> Name {
    data.get(at..at + 4)
        .and_then(|name| name.try_into().ok())
        .unwrap_or_default()
}

fn about(track: &[u8]) -> Option<About> {
    let track = boxes(track)?;
    let header = find(&track, HEADER)?;
    let media = boxes(find(&track, MEDIA)?)?;
    let media_header = find(&media, MEDIA_HEADER).unwrap_or_default();
    let is_long = |data: &[u8]| data.first() == Some(&1);
    let packed = number_at(media_header, if is_long(media_header) { 32 } else { 20 }, 2);
    let letters = [10, 5, 0].map(|by| ((packed >> by & 31) as u8 + 0x60) as char);
    // Older codes of `QuickTime` are plain numbers, of which 0 is English.
    let language = match packed {
        0 => "en".to_owned(),
        0x400.. if letters.iter().all(char::is_ascii_lowercase) => {
            short_code(&letters.iter().collect::<String>())
        }
        _ => String::new(),
    };
    let table = find(&media, *b"minf")
        .and_then(boxes)
        .and_then(|minf| find(&minf, *b"stbl"))
        .and_then(boxes)
        .unwrap_or_default();
    let entry = find(&table, *b"stsd").unwrap_or_default();
    let format = name_at(entry, 12);
    let user = find(&track, USER_DATA).and_then(boxes).unwrap_or_default();
    let title = find(&user, NAME).unwrap_or_default();
    let chapters = find(&track, REFERENCES)
        .and_then(boxes)
        .and_then(|all| find(&all, *b"chap"))
        .unwrap_or_default();
    let end = header.len().saturating_sub(8);
    Some(About {
        id: number_at(header, if is_long(header) { 20 } else { 12 }, 4),
        kind: name_at(find(&media, HANDLER)?, 8),
        language,
        title: String::from_utf8_lossy(title).trim_matches('\0').to_owned(),
        is_forced: &format == b"tx3g" && number_at(entry, 24, 4) as u32 & FORCED != 0,
        format,
        width: number_at(header, end, 2) as u16,
        height: number_at(header, end + 4, 2) as u16,
        chapters: chapters
            .chunks_exact(4)
            .map(|id| number_at(id, 0, 4))
            .collect(),
    })
}

fn tracks(movie: &[u8]) -> Result<Vec<About>> {
    let all = boxes(movie).ok_or_else(bad)?;
    let tracks = all.iter().filter(|(name, _)| *name == TRACK);
    tracks
        .map(|(_, data)| about(data).ok_or_else(bad))
        .collect()
}

fn is_subtitles(track: &About, all: &[About]) -> bool {
    matches!(&track.kind, b"sbtl" | b"subt" | b"text" | b"clcp")
        && !all.iter().any(|other| other.chapters.contains(&track.id))
}

pub(super) fn list(file: &mut File) -> Result<Embedded> {
    let parts = parts(file)?;
    let movie = parts.iter().find(|part| part.name == MOVIE);
    let movie = movie.ok_or_else(|| damaged("there is no movie"))?;
    let all = tracks(&bytes_at(file, movie.data..movie.whole.end)?)?;
    let shown = all.iter().filter(|track| is_subtitles(track, &all));
    let shown = shown.map(|track| Track {
        id: track.id,
        language: track.language.clone(),
        title: track.title.clone(),
        format: match &track.format {
            b"tx3g" | b"text" => "Timed text".into(),
            b"wvtt" => "WebVTT".into(),
            b"stpp" => "TTML".into(),
            b"c608" | b"c708" => "Closed captions".into(),
            b"mp4s" => "DVD (VobSub)".into(),
            other => String::from_utf8_lossy(other).trim().to_owned(),
        },
        is_forced: track.is_forced,
        is_for_deaf: &track.kind == b"clcp",
    });
    // Nothing can be added after a part that has no end, and a film in pieces has none in one place.
    let is_whole = !parts
        .iter()
        .any(|part| part.name == *b"moof" || part.is_open);
    Ok(Embedded {
        can_edit: is_whole && all.iter().any(|track| &track.kind == b"vide"),
        tracks: shown.collect(),
    })
}

/// A line as it is kept: its length, itself, and which letters are bold and such.
fn sample(text: &str) -> Vec<u8> {
    let mut words = String::new();
    let mut letters = 0_u16;
    let mut face = 0_u8;
    let mut runs: Vec<(u16, u16, u8)> = Vec::new();
    let mut rest = text;
    while let Some(letter) = rest.chars().next() {
        let marks = [("<b>", 1_u8), ("<i>", 2), ("<u>", 4)];
        if let Some((mark, bit)) = marks.iter().find(|(mark, _)| rest.starts_with(mark)) {
            face |= bit;
            rest = &rest[mark.len()..];
            continue;
        }
        let marks = [("</b>", 1_u8), ("</i>", 2), ("</u>", 4)];
        if let Some((mark, bit)) = marks.iter().find(|(mark, _)| rest.starts_with(mark)) {
            face &= !bit;
            rest = &rest[mark.len()..];
            continue;
        }
        // Its length has to fit.
        if words.len() + letter.len_utf8() > usize::from(u16::MAX) {
            break;
        }
        words.push(letter);
        if face != 0 {
            match runs.last_mut() {
                Some((_, end, last)) if *end == letters && *last == face => *end += 1,
                _ => runs.push((letters, letters + 1, face)),
            }
        }
        letters += 1;
        rest = &rest[letter.len_utf8()..];
    }
    let mut all = (words.len() as u16).to_be_bytes().to_vec();
    all.extend(words.as_bytes());
    if !runs.is_empty() {
        let mut data = (runs.len() as u16).to_be_bytes().to_vec();
        for (start, end, face) in runs {
            data.extend(style(start, end, face));
        }
        all.extend(boxed(*b"styl", &data));
    }
    all
}

fn style(start: u16, end: u16, face: u8) -> Vec<u8> {
    let mut all = [start.to_be_bytes(), end.to_be_bytes(), [0, 1]].concat();
    all.extend([face, 18, 0xFF, 0xFF, 0xFF, 0xFF]);
    all
}

fn words(all: &[u32]) -> Vec<u8> {
    all.iter().flat_map(|word| word.to_be_bytes()).collect()
}

/// The lines of some subtitles: everything there is between the first moment and the last.
struct Samples {
    data: Vec<u8>,
    /// How long each is shown, and its size.
    each: Vec<(u32, u32)>,
    length: u64,
}

impl Samples {
    fn of(added: &Added) -> Result<Self> {
        let mut all = Self {
            data: Vec::new(),
            each: Vec::new(),
            length: 0,
        };
        for line in added.sheet.one_at_a_time() {
            if line.start > all.length {
                all.add(line.start, &[0, 0])?;
            }
            all.add(line.end, &sample(&line.text))?;
        }
        Ok(all)
    }

    fn add(&mut self, until: u64, data: &[u8]) -> Result<()> {
        let time = u32::try_from(until - self.length).map_err(|_| damaged("a line is too long"))?;
        self.each.push((time, data.len() as u32));
        self.data.extend(data);
        self.length = until;
        Ok(())
    }
}

/// A track for some subtitles, which are at `place` in the file.
fn track(
    id: u32,
    added: &Added,
    samples: &Samples,
    place: u64,
    movie_scale: u64,
    size: (u16, u16),
) -> Vec<u8> {
    let count = samples.each.len() as u32;
    let length = u32::try_from(samples.length * movie_scale / u64::from(SCALE)).unwrap_or(u32::MAX);
    let (width, height) = size;
    // At the bottom of the picture.
    let own_height = height / 5;
    let mut turn = NO_TURN;
    turn[7] = u32::from(height - own_height) << 16;
    // It is there for when it is chosen, and of the group of which one is shown.
    let mut header = words(&[2, 0, 0, id, 0, length, 0, 0, 0x0000_0002, 0]);
    header.extend(words(&turn));
    header.extend(words(&[
        u32::from(width) << 16,
        u32::from(own_height) << 16,
    ]));

    let code = long_codes(&added.about.language).1;
    let packed = code
        .bytes()
        .fold(0_u32, |all, letter| all << 5 | u32::from(letter - 0x60));
    let media_length = u32::try_from(samples.length).unwrap_or(u32::MAX);
    let media_header = words(&[0, 0, 0, SCALE, media_length, packed << 16]);
    let mut handler = words(&[0, 0]);
    handler.extend(b"sbtl\0\0\0\0\0\0\0\0\0\0\0\0SubtitleHandler\0");

    let mut entry = vec![0, 0, 0, 0, 0, 0, 0, 1];
    let flags = if added.about.is_forced { FORCED } else { 0 };
    entry.extend(flags.to_be_bytes());
    entry.extend([1, 0xFF, 0, 0, 0, 0]);
    let place_in_picture = [0, 0, own_height, width];
    entry.extend(place_in_picture.iter().flat_map(|side| side.to_be_bytes()));
    entry.extend(style(0, 0, 0));
    entry.extend(boxed(*b"ftab", b"\0\x01\0\x01\x05Arial"));
    let entry = [words(&[0, 1]), boxed(*b"tx3g", &entry)].concat();
    let mut times = words(&[0, count]);
    times.extend(samples.each.iter().flat_map(|(time, _)| words(&[1, *time])));
    let mut sizes = words(&[0, 0, count]);
    sizes.extend(samples.each.iter().flat_map(|(_, size)| size.to_be_bytes()));
    let table = [
        boxed(*b"stsd", &entry),
        boxed(*b"stts", &times),
        boxed(*b"stsc", &words(&[0, 1, 1, count, 1])),
        boxed(*b"stsz", &sizes),
        boxed(
            *b"co64",
            &[words(&[0, 1]), place.to_be_bytes().to_vec()].concat(),
        ),
    ];
    let here = boxed(
        *b"dref",
        &[words(&[0, 1]), boxed(*b"url ", &words(&[1]))].concat(),
    );
    let information = [
        boxed(*b"nmhd", &words(&[0])),
        boxed(*b"dinf", &here),
        boxed(*b"stbl", &table.concat()),
    ];
    let media = [
        boxed(MEDIA_HEADER, &media_header),
        boxed(HANDLER, &handler),
        boxed(*b"minf", &information.concat()),
    ];
    let mut all = [boxed(HEADER, &header), boxed(MEDIA, &media.concat())].concat();
    if !added.about.title.is_empty() {
        all.extend(boxed(USER_DATA, &boxed(NAME, added.about.title.as_bytes())));
    }
    boxed(TRACK, &all)
}

/// A track without what it says of those that are gone.
fn without(data: &[u8], gone: &[u64]) -> Option<Vec<u8>> {
    let mut all = Vec::new();
    for (name, data) in boxes(data)? {
        if name != REFERENCES {
            all.extend(boxed(name, data));
            continue;
        }
        let mut references = Vec::new();
        for (name, ids) in boxes(data)? {
            let ids = ids.chunks_exact(4);
            let ids: Vec<u8> = ids
                .filter(|id| !gone.contains(&number_at(id, 0, 4)))
                .flatten()
                .copied()
                .collect();
            if !ids.is_empty() {
                references.extend(boxed(name, &ids));
            }
        }
        if !references.is_empty() {
            all.extend(boxed(REFERENCES, &references));
        }
    }
    Some(all)
}

pub(super) fn edit(file: &mut File, remove: &[u64], added: &[Added]) -> Result<()> {
    let parts = parts(file)?;
    let length = length_of(file)?;
    if parts
        .iter()
        .any(|part| part.name == *b"moof" || part.is_open)
    {
        return Err(no_room());
    }
    let place = parts.iter().position(|part| part.name == MOVIE);
    let place = place.ok_or_else(|| damaged("there is no movie"))?;
    let old = bytes_at(file, parts[place].data..parts[place].whole.end)?;
    let all = tracks(&old)?;
    let gone: Vec<u64> = all
        .iter()
        .filter(|track| remove.contains(&track.id) && is_subtitles(track, &all))
        .map(|track| track.id)
        .collect();
    let last = all.iter().map(|track| track.id).max().unwrap_or(0) as u32;
    let film = all.iter().find(|track| &track.kind == b"vide");
    let size = film.map_or((640, 360), |track| (track.width, track.height));
    let samples: Vec<_> = added.iter().map(Samples::of).collect::<Result<_>>()?;

    // The movie, when the lines are in the file from `place` on. Its length does not depend on that.
    let movie = |place: u64| -> Option<Vec<u8>> {
        let inner = boxes(&old)?;
        let header = find(&inner, *b"mvhd")?;
        let at = if header.first() == Some(&1) { 20 } else { 12 };
        let scale = number_at(header, at, 4).max(1);
        let mut new = Vec::new();
        let mut is_added = false;
        for (at, (name, data)) in inner.iter().enumerate() {
            match *name {
                TRACK if about(data).is_some_and(|track| gone.contains(&track.id)) => {}
                TRACK if !gone.is_empty() => new.extend(boxed(TRACK, &without(data, &gone)?)),
                name if &name == b"mvhd" => {
                    let mut header = data.to_vec();
                    // The number for the next track.
                    let end = header.len().checked_sub(4)?;
                    let next = last + added.len() as u32 + 1;
                    header[end..].copy_from_slice(&next.to_be_bytes());
                    new.extend(boxed(name, &header));
                }
                name if FREE.contains(&name) => {}
                name => new.extend(boxed(name, data)),
            }
            // After the last of the others.
            let has_more = inner[at + 1..].iter().any(|(name, _)| *name == TRACK);
            if !has_more && !is_added {
                is_added = true;
                let mut from = place;
                for ((id, added), samples) in (last + 1..).zip(added).zip(&samples) {
                    new.extend(track(id, added, samples, from, scale, size));
                    from += samples.data.len() as u64;
                }
            }
        }
        Some(boxed(MOVIE, &new))
    };

    let after = parts[place + 1..].iter();
    let after = after.take_while(|part| FREE.contains(&part.name));
    let holes = std::iter::once(&parts[place]).chain(after);
    let holes = holes.map(|part| part.whole.clone()).collect();
    let mut room = Room::new(holes, START, Some(length));
    let mut patches = Patches::default();
    let movie_place = room.take(movie(0).ok_or_else(bad)?.len() as u64)?;
    let mut place = 0;
    if !samples.is_empty() {
        let data: Vec<u8> = samples
            .iter()
            .flat_map(|s| s.data.iter().copied())
            .collect();
        let data = boxed(DATA, &data);
        let at = room.take(data.len() as u64)?;
        place = at + START;
        patches.add(at, data);
    }
    patches.add(movie_place, movie(place).ok_or_else(bad)?);
    patches.length = room.end;
    for hole in room.left() {
        let size = u32::try_from(hole.end - hole.start).map_err(|_| no_room())?;
        patches.add(hole.start, [&size.to_be_bytes(), &FREE[0][..]].concat());
    }
    patches.write(file)
}

#[cfg(test)]
mod tests {
    use super::super::super::tests::Folder;
    use super::super::{edit, list, New};
    use super::*;

    const PICTURES: &[u8] = b"pictures";

    /// A film of one picture, with its movie before or after it.
    fn film(is_first: bool) -> Vec<u8> {
        let mut about = [0; 100];
        about[12..16].copy_from_slice(&600_u32.to_be_bytes());
        about[99] = 2;
        let mut header = [0; 84];
        header[15] = 1;
        header[76..78].copy_from_slice(&640_u16.to_be_bytes());
        header[80..82].copy_from_slice(&360_u16.to_be_bytes());
        let mut handler = vec![0; 24];
        handler[8..12].copy_from_slice(b"vide");
        let media = boxed(HANDLER, &handler);
        let track = [boxed(HEADER, &header), boxed(MEDIA, &media)].concat();
        let movie = [
            boxed(*b"mvhd", &about),
            boxed(TRACK, &track),
            boxed(USER_DATA, b""),
        ];
        let movie = boxed(MOVIE, &movie.concat());
        let start = boxed(*b"ftyp", b"isom\0\0\0\0isom");
        let data = boxed(DATA, PICTURES);
        if is_first {
            [start, movie, data].concat()
        } else {
            [start, data, movie].concat()
        }
    }

    fn movie_of(path: &std::path::Path) -> Vec<u8> {
        let mut file = File::open(path).expect("opens");
        let parts = parts(&mut file).expect("parts");
        let movies: Vec<_> = parts.iter().filter(|part| part.name == MOVIE).collect();
        assert_eq!(movies.len(), 1);
        bytes_at(&mut file, movies[0].data..movies[0].whole.end).expect("movie")
    }

    fn inside<'a>(data: &'a [u8], path: &[&[u8; 4]]) -> &'a [u8] {
        path.iter().fold(data, |data, name| {
            find(&boxes(data).expect("boxes"), **name).expect("found")
        })
    }

    #[test]
    fn subtitles_go_in_and_come_out() {
        let folder = Folder::new("subtitles_movie");
        let text = "1\n00:00:01,000 --> 00:00:02,000\n<i>Hé</i> you\n\n2\n00:00:02,000 --> 00:00:03,500\nmore\n";
        let new = New {
            path: folder.file("a.srt", text.as_bytes()),
            language: "de".into(),
            title: "Mine".into(),
            is_forced: true,
        };
        for is_first in [true, false] {
            let path = folder.file("a.mp4", &film(is_first));
            assert!(list(&path).expect("listed").can_edit);
            edit(&path, &[], &[new.clone(), new.clone()]).expect("added");
            let found = list(&path).expect("listed").tracks;
            assert_eq!(found.len(), 2);
            assert!(found[1].is_forced);
            assert_eq!((found[1].id, found[1].language.as_str()), (3, "de"));
            assert_eq!(
                (found[1].title.as_str(), found[1].format.as_str()),
                ("Mine", "Timed text")
            );

            // The last track says where its lines are.
            let movie = movie_of(&path);
            let all = boxes(&movie).expect("boxes");
            let (_, last) = all.iter().rfind(|(name, _)| *name == TRACK).expect("track");
            let table = [b"mdia", b"minf", b"stbl"];
            let at = inside(last, &[&table[..], &[b"co64"]].concat());
            let at = number_at(at, 8, 8) as usize;
            let bytes = std::fs::read(&path).expect("read");
            let first = [&[0, 0, 0, 7][..], "Hé you".as_bytes()].concat();
            assert_eq!(&bytes[at..at + first.len()], first);
            let times = inside(last, &[&table[..], &[b"stts"]].concat());
            assert_eq!(times[4..], words(&[3, 1, 1000, 1, 1000, 1, 1500]));
            assert!(bytes.windows(8).any(|part| part == PICTURES));

            edit(&path, &[1, 2, 3], &[]).expect("removed");
            assert!(list(&path).expect("listed").tracks.is_empty());
            // The film itself cannot be taken out.
            assert_eq!(tracks(&movie_of(&path)).expect("tracks").len(), 1);
        }
    }

    #[test]
    fn a_damaged_film_does_no_harm() {
        let folder = Folder::new("subtitles_movie_damage");
        let new = New {
            path: folder.file("a.srt", b"00:00:01,000 --> 00:00:02,000\nx\n"),
            ..New::default()
        };
        let whole = film(true);
        for place in 0..whole.len() {
            for value in [0, 0x7F, 0xFF] {
                let mut data = whole.clone();
                data[place] = value;
                let path = folder.file("a.mp4", &data);
                let _ = list(&path);
                let _ = edit(&path, &[1], std::slice::from_ref(&new));
            }
        }
    }
}
