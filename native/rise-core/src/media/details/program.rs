//! MPEG-1 and MPEG-2 videos (`.mpg`). The format has no place for tags, so they stand before it,
//! as in an MP3 file, which players skip. Some programs add an ID3v1 tag at the end too.

use std::fs::File;
use std::io::{Cursor, Result};

use lofty::config::{ParseOptions, WriteOptions};
use lofty::error::FileEncodingError;
use lofty::file::AudioFile;
use lofty::id3::v1::Id3v1Tag;
use lofty::mpeg::MpegFile;
use lofty::picture::Picture;
use lofty::tag::TagExt;

use super::id3::Id3;
use super::room::{bytes_at, damaged, length_of, replace, Patches};
use super::small::Id3v1;
use super::{Fields, Number, Properties, Text};

/// The start of a group of sound and pictures, and of pictures alone.
const PACK: [u8; 4] = [0, 0, 1, 0xBA];
const PICTURES: [u8; 4] = [0, 0, 1, 0xB3];
/// The size of an ID3v2 tag's header.
const HEADER: usize = 10;
const OLD: u64 = 128;
/// Space for later edits, so that those need not move the whole film.
const SPACE: usize = 4096;
/// How much of either end to look through.
const END: u64 = 512 * 1024;

/// How long the ID3v2 tag is that a file starts with.
fn tag_length(start: &[u8]) -> u64 {
    let Some(header) = start.get(..HEADER).filter(|h| h.starts_with(b"ID3")) else {
        return 0;
    };
    let size = header[6..].iter();
    let size = size.fold(0, |n, byte| n << 7 | u64::from(byte & 0x7F));
    let footer = if header[5] & 0x10 == 0 { 0 } else { HEADER };
    size + (HEADER + footer) as u64
}

/// Where the film starts. None when it is no such film.
fn film_start(file: &mut File) -> Result<Option<u64>> {
    let length = length_of(file)?;
    let at = tag_length(&bytes_at(file, 0..length.min(HEADER as u64))?);
    if at + 4 > length {
        return Ok(None);
    }
    let start = bytes_at(file, at..at + 4)?;
    Ok((start == PACK || start == PICTURES).then_some(at))
}

/// The time of a pack, in parts of which 90,000 are a second.
fn time_of(pack: &[u8]) -> Option<u64> {
    let bits = pack.get(4..9)?.iter();
    let bits = bits.fold(0_u64, |n, byte| n << 8 | u64::from(*byte));
    let part = |from: u32, count: u32| bits >> from & ((1 << count) - 1);
    match pack[4] >> 4 {
        0b0010 => Some(part(33, 3) << 30 | part(17, 15) << 15 | part(1, 15)),
        n if n >> 2 == 0b01 => Some(part(35, 3) << 30 | part(19, 15) << 15 | part(3, 15)),
        _ => None,
    }
}

fn properties(file: &mut File, at: u64) -> Result<Properties> {
    let length = length_of(file)?;
    let start = bytes_at(file, at..length.min(at + END))?;
    let end = bytes_at(file, length.saturating_sub(END).max(at)..length)?;
    let mut properties = Properties::default();
    let pictures = memchr::memmem::find(&start, &PICTURES);
    if let Some(size) = pictures.and_then(|at| start.get(at + 4..at + 7)) {
        let [a, b, c] = [size[0], size[1], size[2]].map(u32::from);
        (properties.width, properties.height) = (a << 4 | b >> 4, (b & 15) << 8 | c);
    }
    let first = memchr::memmem::find_iter(&start, &PACK).find_map(|at| time_of(&start[at..]));
    let last = memchr::memmem::rfind_iter(&end, &PACK).find_map(|at| time_of(&end[at..]));
    if let (Some(first), Some(last)) = (first, last) {
        properties.duration_ms = last.saturating_sub(first) / 90;
    }
    Ok(properties)
}

pub(super) struct Program(Id3);

/// The one at the end, which holds little.
pub(super) struct Old(Id3v1);

/// None when it is no such film.
pub(super) fn read(file: &mut File) -> Result<Option<(Program, Option<Old>, Properties)>> {
    let Some(at) = film_start(file)? else {
        return Ok(None);
    };
    let tag = if at == 0 {
        Id3::new()
    } else {
        let data = bytes_at(file, 0..at)?;
        Id3::parse(&data).ok_or_else(|| damaged("the tag cannot be read"))?
    };
    let length = length_of(file)?;
    let mut old = None;
    if length >= at + OLD {
        let end = bytes_at(file, length - OLD..length)?;
        if end.starts_with(b"TAG") {
            // It only looks for one behind something else.
            let data = [vec![0; 256], end].concat();
            let options = ParseOptions::new().read_properties(false);
            let found = MpegFile::read_from(&mut Cursor::new(data), options);
            let found: Option<Id3v1Tag> = found.ok().and_then(|mut f| f.remove_id3v1());
            old = found.map(|tag| Old(Id3v1(tag)));
        }
    }
    Ok(Some((Program(tag), old, properties(file, at)?)))
}

impl Fields for Program {
    fn text(&self, field: Text) -> Vec<String> {
        self.0.text(field)
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        self.0.set_text(field, values);
    }

    fn number(&self, field: Number) -> u32 {
        self.0.number(field)
    }

    fn set_number(&mut self, field: Number, value: u32) {
        self.0.set_number(field, value);
    }

    fn rating(&self) -> Option<f64> {
        self.0.rating()
    }

    fn set_rating(&mut self, stars: u8) {
        self.0.set_rating(stars);
    }

    fn pictures(&self) -> Vec<Picture> {
        self.0.pictures()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.0.set_pictures(pictures);
    }

    fn save(
        &self,
        file: &mut File,
        options: WriteOptions,
    ) -> std::result::Result<(), FileEncodingError> {
        let old = film_start(file)?.ok_or_else(|| damaged("there is no film"))?;
        let mut data = self.0.data(options)?;
        if !data.is_empty() {
            // The size includes the space, and leaves out the header.
            let room = usize::try_from(old).unwrap_or(0);
            let length = if (data.len()..=data.len() + 16 * SPACE).contains(&room) {
                room
            } else {
                data.len() + SPACE
            };
            data.resize(length, 0);
            let size = length - HEADER;
            for (byte, shift) in data[6..HEADER].iter_mut().zip([21, 14, 7, 0]) {
                *byte = (size >> shift & 0x7F) as u8;
            }
        }
        Ok(replace(file, 0..old, &data)?)
    }
}

impl Fields for Old {
    fn text(&self, field: Text) -> Vec<String> {
        self.0.text(field)
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        self.0.set_text(field, values);
    }

    fn number(&self, field: Number) -> u32 {
        self.0.number(field)
    }

    fn set_number(&mut self, field: Number, value: u32) {
        self.0.set_number(field, value);
    }

    fn save(
        &self,
        file: &mut File,
        options: WriteOptions,
    ) -> std::result::Result<(), FileEncodingError> {
        let mut data = Vec::new();
        self.0 .0.dump_to(&mut data, options)?;
        if data.len() as u64 != OLD {
            return Err(damaged("the old tag has another size").into());
        }
        let mut patches = Patches::default();
        patches.add(length_of(file)? - OLD, data);
        Ok(patches.write(file)?)
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;

    fn pack(seconds: u64, is_newer: bool) -> Vec<u8> {
        let time = seconds * 90_000;
        let (a, b, c) = (time >> 30 & 7, time >> 15 & 0x7FFF, time & 0x7FFF);
        let bits = if is_newer {
            0b01 << 38 | a << 35 | 1 << 34 | b << 19 | 1 << 18 | c << 3 | 1 << 2
        } else {
            0b0010 << 36 | a << 33 | 1 << 32 | b << 17 | 1 << 16 | c << 1 | 1
        };
        [&PACK[..], &bits.to_be_bytes()[3..], &[0x55; 9]].concat()
    }

    fn film(is_newer: bool) -> Vec<u8> {
        let pictures = [&PICTURES[..], &[0x16, 0x01, 0x20], &[0x33; 50]].concat();
        [
            pack(1, is_newer),
            pictures,
            pack(9, is_newer),
            vec![0x44; 40],
        ]
        .concat()
    }

    fn old_tag() -> Vec<u8> {
        let mut tag = b"TAGOld name".to_vec();
        tag.resize(128, 0);
        tag
    }

    #[test]
    fn an_edit_stands_before_the_film() {
        for is_newer in [false, true] {
            let folder = Folder::new(&format!("mpg{is_newer}"));
            let path = folder.file("a.mpg", &film(is_newer));
            let before = read(&path).expect("read");
            assert_eq!((before.width, before.height), (352, 288));
            assert_eq!((before.duration_ms, before.title.as_str()), (8000, ""));
            write(&path, &full()).expect("written");
            let after = read(&path).expect("read");
            assert_eq!(
                (after.artist.as_str(), after.duration_ms),
                ("One; Two; Three", 8000)
            );
            assert_eq!((after.year, after.rating), (1997, Some(4.0)));
            assert_eq!(after.artwork, full().artwork);
            let data = std::fs::read(&path).expect("file");
            assert!(data.starts_with(b"ID3") && data.ends_with(&film(is_newer)));
            // A second one fits in the space of the first.
            let title = Edit {
                title: Some("A longer title than before".to_owned()),
                ..Edit::default()
            };
            write(&path, &title).expect("written");
            let again = std::fs::read(&path).expect("file");
            assert_eq!(
                (again.len(), read(&path).expect("read").album),
                (data.len(), after.album)
            );
            assert_eq!(
                read(&path).expect("read").title,
                "A longer title than before"
            );
        }
    }

    #[test]
    fn a_tag_at_the_end_is_kept_alike() {
        let folder = Folder::new("mpgold");
        let data = [film(true), old_tag()].concat();
        let path = folder.file("a.mpg", &data);
        assert_eq!(read(&path).expect("read").title, "Old name");
        let title = Edit {
            title: Some("New".to_owned()),
            ..Edit::default()
        };
        write(&path, &title).expect("written");
        let after = std::fs::read(&path).expect("file");
        assert_eq!(read(&path).expect("read").title, "New");
        assert_eq!(after[after.len() - 128..][..7], *b"TAGNew\0");
        assert_eq!(
            after[after.len() - data.len()..][..film(true).len()],
            film(true)
        );
    }

    #[test]
    fn a_tag_without_anything_is_removed() {
        let folder = Folder::new("mpgnone");
        let path = folder.file("a.mpg", &film(false));
        for title in ["New", ""] {
            let edit = Edit {
                title: Some(title.to_owned()),
                ..Edit::default()
            };
            write(&path, &edit).expect("written");
        }
        assert_eq!(std::fs::read(&path).expect("file"), film(false));
    }

    #[test]
    fn damage_is_an_error() {
        survives_damage("a.mpg", &[film(true), old_tag()].concat());
        let folder = Folder::new("mpgtag");
        let path = folder.file("b.mpg", &film(false));
        write(
            &path,
            &Edit {
                title: Some("T".to_owned()),
                ..Edit::default()
            },
        )
        .expect("written");
        let mut data = std::fs::read(&path).expect("file");
        data.truncate(60);
        survives_damage("b.mpg", &data);
    }
}
