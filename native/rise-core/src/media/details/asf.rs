//! ASF: WMA and WMV files. All of their tags are in the header at the start.

use std::fs::File;
use std::io::{Read, Result, Seek, SeekFrom, Write};

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::picture::{MimeType, Picture, PictureType};

use super::room::{bytes_at, damaged, length_of};
use super::{leading_number, pair_of, pair_text, Fields, Number, Properties, Text, BETWEEN};

type Id = [u8; 16];

pub(super) const HEADER: Id = id(0x75B2_2630, 0x668E, 0x11CF, 0xA6D9_00AA_0062_CE6C);
const FILE: Id = id(0x8CAB_DCA1, 0xA947, 0x11CF, 0x8EE4_00C0_0C20_5365);
const STREAM: Id = id(0xB7DC_0791, 0xA9B7, 0x11CF, 0x8EE6_00C0_0C20_5365);
const VIDEO: Id = id(0xBC19_EFC0, 0x5B4D, 0x11CF, 0xA8FD_0080_5F5C_442B);
const SOUND: Id = id(0xF869_9E40, 0x5B4D, 0x11CF, 0xA8FD_0080_5F5C_442B);
const DESCRIPTION: Id = id(0x75B2_2633, 0x668E, 0x11CF, 0xA6D9_00AA_0062_CE6C);
const MORE: Id = id(0xD2D0_A440, 0xE307, 0x11D2, 0x97F0_00A0_C95E_A850);
const EXTENSION: Id = id(0x5FBF_03B5, 0xA92E, 0x11CF, 0x8EE3_00C0_0C20_5365);
const LIBRARY: Id = id(0x4423_1C94, 0x9498, 0x49D1, 0xA141_1D13_4E45_7054);
const PADDING: Id = id(0x1806_D474, 0xCADF, 0x4509, 0xA4BA_9AAB_CB96_AAE8);

/// The id and the size of an object.
const START: usize = 24;
/// Of the header: also the number of objects, and two bytes that are always the same.
const HEADER_START: usize = START + 6;
/// Of the extension: also an id, a number and a size.
const EXTENSION_START: usize = 22;
/// Space for later edits, so that they do not have to move everything.
const SPACE: usize = 4096;

/// An id as it is written: its first parts are little-endian.
const fn id(a: u32, b: u16, c: u16, d: u64) -> Id {
    let (a, b, c, d) = (
        a.to_le_bytes(),
        b.to_le_bytes(),
        c.to_le_bytes(),
        d.to_be_bytes(),
    );
    [
        a[0], a[1], a[2], a[3], b[0], b[1], c[0], c[1], d[0], d[1], d[2], d[3], d[4], d[5], d[6],
        d[7],
    ]
}

/// Goes through bytes. None after the end.
struct Reader<'a>(&'a [u8]);

impl<'a> Reader<'a> {
    fn bytes(&mut self, length: usize) -> Option<&'a [u8]> {
        let bytes = self.0.get(..length)?;
        self.0 = &self.0[length..];
        Some(bytes)
    }

    fn number(&mut self, width: usize) -> Option<usize> {
        usize::try_from(number(self.bytes(width)?)).ok()
    }
}

fn number(data: &[u8]) -> u64 {
    let bytes = data.iter().take(8).rev();
    bytes.fold(0, |n, b| n << 8 | u64::from(*b))
}

fn number_at(data: &[u8], at: usize, width: usize) -> u64 {
    data.get(at..at + width).map_or(0, number)
}

fn text_of(data: &[u8]) -> String {
    let units = data
        .chunks_exact(2)
        .map(|b| u16::from_le_bytes([b[0], b[1]]));
    let units: Vec<_> = units.take_while(|unit| *unit != 0).collect();
    String::from_utf16_lossy(&units)
}

/// With the zero at its end.
fn text(text: &str) -> Vec<u8> {
    let units = text.encode_utf16().chain([0]);
    units.flat_map(u16::to_le_bytes).collect()
}

fn objects(data: &[u8]) -> Option<Vec<(Id, Vec<u8>)>> {
    let mut rest = Reader(data);
    let mut all = Vec::new();
    while !rest.0.is_empty() {
        let id = rest.bytes(16)?.try_into().ok()?;
        let size = rest.number(8)?.checked_sub(START)?;
        all.push((id, rest.bytes(size)?.to_vec()));
    }
    Some(all)
}

fn object(id: &Id, data: &[u8]) -> Vec<u8> {
    let size = (data.len() + START) as u64;
    [id, &size.to_le_bytes()[..], data].concat()
}

const TEXT: u16 = 0;
const BYTES: u16 = 1;
const LONG: u16 = 3;

/// A named value.
struct Value {
    /// The language and the stream, in the library.
    of: Option<[u8; 4]>,
    name: String,
    kind: u16,
    data: Vec<u8>,
}

impl Value {
    fn text(&self) -> String {
        match self.kind {
            TEXT => text_of(&self.data),
            BYTES => String::new(),
            _ => number(&self.data).to_string(),
        }
    }

    /// Whether only the library can hold it.
    fn is_large(&self) -> bool {
        self.of.is_some() || self.data.len() > usize::from(u16::MAX)
    }
}

fn values(data: &[u8]) -> Option<Vec<Value>> {
    let mut rest = Reader(data);
    let count = rest.number(2)?;
    let value = |_| {
        let length = rest.number(2)?;
        let name = text_of(rest.bytes(length)?);
        let kind = rest.number(2)? as u16;
        let length = rest.number(2)?;
        let data = rest.bytes(length)?.to_vec();
        Some(Value {
            of: None,
            name,
            kind,
            data,
        })
    };
    (0..count).map(value).collect()
}

fn library(data: &[u8]) -> Option<Vec<Value>> {
    let mut rest = Reader(data);
    let count = rest.number(2)?;
    let value = |_| {
        let of = rest.bytes(4)?.try_into().ok();
        let name = rest.number(2)?;
        let kind = rest.number(2)? as u16;
        let length = rest.number(4)?;
        let name = text_of(rest.bytes(name)?);
        let data = rest.bytes(length)?.to_vec();
        Some(Value {
            of,
            name,
            kind,
            data,
        })
    };
    (0..count).map(value).collect()
}

fn count_of(all: &[&Value]) -> [u8; 2] {
    (all.len() as u16).to_le_bytes()
}

fn values_data(all: &[&Value]) -> Vec<u8> {
    let mut data = count_of(all).to_vec();
    for value in all {
        let name = text(&value.name);
        data.extend((name.len() as u16).to_le_bytes());
        data.extend(name);
        data.extend(value.kind.to_le_bytes());
        data.extend((value.data.len() as u16).to_le_bytes());
        data.extend(&value.data);
    }
    data
}

fn library_data(all: &[&Value]) -> Vec<u8> {
    let mut data = count_of(all).to_vec();
    for value in all {
        let name = text(&value.name);
        data.extend(value.of.unwrap_or_default());
        data.extend((name.len() as u16).to_le_bytes());
        data.extend(value.kind.to_le_bytes());
        data.extend((value.data.len() as u32).to_le_bytes());
        data.extend(name);
        data.extend(&value.data);
    }
    data
}

/// The texts that every file can have, in their order: title, author, copyright, description and
/// rating.
#[derive(Default)]
struct Description([Vec<u8>; 5]);

impl Description {
    fn read(data: &[u8]) -> Option<Self> {
        let mut rest = Reader(data);
        let mut lengths = [0; 5];
        for length in &mut lengths {
            *length = rest.number(2)?;
        }
        let mut all = Self::default();
        for (text, length) in all.0.iter_mut().zip(lengths) {
            *text = rest.bytes(length)?.to_vec();
        }
        Some(all)
    }

    fn data(&self) -> Vec<u8> {
        let lengths = self
            .0
            .iter()
            .flat_map(|text| (text.len() as u16).to_le_bytes());
        lengths.chain(self.0.iter().flatten().copied()).collect()
    }
}

const TITLE: usize = 0;
const AUTHOR: usize = 1;
const COPYRIGHT: usize = 2;
const COMMENT: usize = 3;

/// Where some programs keep the comment, rather than in the description.
const OTHER_COMMENT: &str = "WM/Text";
const YEAR: &str = "WM/Year";
const TRACK: &str = "WM/TrackNumber";
const TRACK_COUNT: &str = "TrackTotal";
const DISC: &str = "WM/PartOfSet";
const TEMPO: &str = "WM/BeatsPerMinute";
const RATING: &str = "WM/SharedUserRating";
const PICTURE: &str = "WM/Picture";

fn name(field: Text) -> Option<&'static str> {
    match field {
        Text::Subtitle => Some("WM/SubTitle"),
        Text::AlbumArtists => Some("WM/AlbumArtist"),
        Text::Composers => Some("WM/Composer"),
        Text::Conductor => Some("WM/Conductor"),
        Text::Album => Some("WM/AlbumTitle"),
        Text::Genres => Some("WM/Genre"),
        Text::Grouping => Some("WM/ContentGroupDescription"),
        Text::Lyrics => Some("WM/Lyrics"),
        // The description is what programs show as the comment.
        Text::Title | Text::Performers | Text::Copyright | Text::Comment | Text::Description => {
            None
        }
    }
}

#[derive(Default)]
pub(super) struct Asf {
    description: Description,
    values: Vec<Value>,
}

fn header(file: &mut File) -> Result<Vec<u8>> {
    let start = bytes_at(file, 0..HEADER_START as u64)?;
    if start[..16] != HEADER {
        return Err(damaged("there is no header"));
    }
    bytes_at(file, 0..number(&start[16..START]))
}

fn header_objects(header: &[u8]) -> Result<Vec<(Id, Vec<u8>)>> {
    let objects = header.get(HEADER_START..).and_then(objects);
    objects.ok_or_else(|| damaged("the header is damaged"))
}

fn extension_objects(data: &[u8]) -> Result<Vec<(Id, Vec<u8>)>> {
    let objects = data.get(EXTENSION_START..).and_then(objects);
    objects.ok_or_else(|| damaged("the header is damaged"))
}

pub(super) fn read(file: &mut File) -> Result<(Asf, Properties)> {
    let bad = || damaged("the tags are damaged");
    let mut all = Asf::default();
    let mut properties = Properties::default();
    let mut objects = header_objects(&header(file)?)?;
    let extensions = objects.iter().filter(|(id, _)| *id == EXTENSION);
    let inner: Vec<_> = extensions
        .map(|(_, data)| extension_objects(data))
        .collect::<Result<_>>()?;
    objects.extend(inner.into_iter().flatten());
    for (id, data) in &objects {
        match *id {
            // The time to play includes that to fill up at the start, which is in milliseconds.
            FILE => {
                let whole = number_at(data, 40, 8) / 10_000;
                properties.duration_ms = whole.saturating_sub(number_at(data, 56, 8));
            }
            STREAM if data.starts_with(&VIDEO) => {
                properties.width = number_at(data, 54, 4) as u32;
                properties.height = number_at(data, 58, 4) as u32;
            }
            STREAM if data.starts_with(&SOUND) && properties.kbps == 0 => {
                properties.kbps = (number_at(data, 54 + 8, 4) * 8 / 1000) as u32;
            }
            DESCRIPTION => all.description = Description::read(data).ok_or_else(bad)?,
            MORE => all.values.extend(values(data).ok_or_else(bad)?),
            LIBRARY => all.values.extend(library(data).ok_or_else(bad)?),
            _ => {}
        }
    }
    Ok((all, properties))
}

impl Asf {
    fn named<'a>(&'a self, name: &'a str) -> impl Iterator<Item = &'a Value> {
        self.values
            .iter()
            .filter(move |value| value.name.eq_ignore_ascii_case(name))
    }

    fn get(&self, name: &str) -> Vec<String> {
        let texts = self.named(name).map(Value::text);
        texts.filter(|text| !text.trim().is_empty()).collect()
    }

    fn first(&self, name: &str) -> Option<String> {
        self.get(name).into_iter().next()
    }

    fn set(&mut self, name: &str, value: Option<(u16, Vec<u8>)>) {
        self.values
            .retain(|value| !value.name.eq_ignore_ascii_case(name));
        self.values.extend(value.map(|(kind, data)| Value {
            of: None,
            name: name.to_owned(),
            kind,
            data,
        }));
    }

    fn set_words(&mut self, name: &str, words: &str) {
        self.set(name, (!words.is_empty()).then(|| (TEXT, text(words))));
    }

    fn set_value(&mut self, name: &str, value: u32) {
        self.set(
            name,
            (value > 0).then(|| (LONG, value.to_le_bytes().to_vec())),
        );
    }

    fn place(&self, field: Text) -> Option<usize> {
        match field {
            Text::Title => Some(TITLE),
            Text::Performers => Some(AUTHOR),
            Text::Copyright => Some(COPYRIGHT),
            Text::Comment if self.first(OTHER_COMMENT).is_none() => Some(COMMENT),
            _ => None,
        }
    }

    /// The header with these tags, before its space, and where the size of the file is in it.
    fn header(&self, old: &[u8]) -> Result<(Vec<u8>, u32, Option<usize>)> {
        let (large, small): (Vec<_>, Vec<_>) = self.values.iter().partition(|v| v.is_large());
        let mut objects = header_objects(old)?;
        objects.retain(|(id, _)| ![DESCRIPTION, MORE, PADDING].contains(id));
        if let Some((_, data)) = objects.iter_mut().find(|(id, _)| *id == EXTENSION) {
            let mut inner = extension_objects(data)?;
            inner.retain(|(id, _)| *id != LIBRARY);
            if !large.is_empty() {
                inner.push((LIBRARY, library_data(&large)));
            }
            let inner: Vec<u8> = inner.iter().flat_map(|(id, d)| object(id, d)).collect();
            data.truncate(EXTENSION_START - 4);
            data.extend((inner.len() as u32).to_le_bytes());
            data.extend(inner);
        } else if !large.is_empty() {
            return Err(damaged("the header has no place for something this large"));
        }
        if self.description.0.iter().any(|text| !text.is_empty()) {
            objects.push((DESCRIPTION, self.description.data()));
        }
        if !small.is_empty() {
            objects.push((MORE, values_data(&small)));
        }
        let mut all = old[..HEADER_START].to_vec();
        let mut size = None;
        for (id, data) in &objects {
            if *id == FILE && data.len() >= 24 {
                size = Some(all.len() + START + 16);
            }
            all.extend(object(id, data));
        }
        Ok((all, objects.len() as u32, size))
    }
}

/// Moves the rest of a file on, from its end so that nothing is overwritten before it was read.
fn shift(file: &mut File, from: u64, by: u64) -> Result<()> {
    const PIECE: u64 = 4 << 20;
    let mut end = length_of(file)?;
    // Fails here rather than halfway when the disk is full.
    file.set_len(end + by)?;
    let mut piece = Vec::new();
    while end > from {
        let start = end.saturating_sub(PIECE).max(from);
        piece.clear();
        file.seek(SeekFrom::Start(start))?;
        file.take(end - start).read_to_end(&mut piece)?;
        file.seek(SeekFrom::Start(start + by))?;
        file.write_all(&piece)?;
        end = start;
    }
    Ok(())
}

/// Between a star and the numbers that Windows Media Player keeps for them.
const STARS: [u32; 5] = [1, 25, 50, 75, 99];

impl Fields for Asf {
    fn text(&self, field: Text) -> Vec<String> {
        let values = match (self.place(field), name(field)) {
            (Some(place), _) => vec![text_of(&self.description.0[place])],
            (None, Some(name)) => self.get(name),
            (None, None) if field == Text::Comment => self.get(OTHER_COMMENT),
            (None, None) => Vec::new(),
        };
        if !field.is_list() {
            return values.into_iter().take(1).collect();
        }
        let parts = values.iter().flat_map(|value| value.split(';'));
        parts.map(|part| part.trim().to_owned()).collect()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        let words = values.join(BETWEEN);
        match (self.place(field), name(field)) {
            (Some(place), _) => {
                let mut data = if words.is_empty() {
                    Vec::new()
                } else {
                    text(&words)
                };
                // Its length is kept in two bytes.
                data.truncate(usize::from(u16::MAX) - 1);
                self.description.0[place] = data;
            }
            (None, Some(name)) => self.set_words(name, &words),
            (None, None) if field == Text::Comment => {
                self.set_words(OTHER_COMMENT, &words);
                if words.is_empty() {
                    self.description.0[COMMENT].clear();
                }
            }
            (None, None) => {}
        }
    }

    fn number(&self, field: Number) -> u32 {
        let of = |name| self.first(name).map_or((0, 0), |text| pair_of(&text));
        match field {
            Number::Year => self.first(YEAR).map_or(0, |year| leading_number(&year)),
            Number::Tempo => of(TEMPO).0,
            Number::Track => of(TRACK).0,
            Number::TrackCount => match of(TRACK).1 {
                0 => of(TRACK_COUNT).0,
                count => count,
            },
            Number::Disc => of(DISC).0,
            Number::DiscCount => of(DISC).1,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let track = self.number(Number::Track);
        let (disc, discs) = (self.number(Number::Disc), self.number(Number::DiscCount));
        let mut set_disc = |disc, discs| {
            self.set_words(DISC, &pair_text(disc, discs).unwrap_or_default());
        };
        match field {
            Number::Year => {
                self.set_words(YEAR, &pair_text(value, 0).unwrap_or_default());
            }
            Number::Tempo => self.set_words(TEMPO, &pair_text(value, 0).unwrap_or_default()),
            Number::Track => {
                let count = self.number(Number::TrackCount);
                self.set_value(TRACK, value);
                self.set_value(TRACK_COUNT, count);
            }
            Number::TrackCount => {
                self.set_value(TRACK, track);
                self.set_value(TRACK_COUNT, value);
            }
            Number::Disc => set_disc(value, discs),
            Number::DiscCount => set_disc(disc, value),
        }
    }

    fn rating(&self) -> Option<f64> {
        let rating: f64 = self.first(RATING)?.trim().parse().ok()?;
        let stars = if rating > 5.0 {
            (rating / 25.0).round_ties_even() + 1.0
        } else {
            rating
        };
        (rating > 0.0).then(|| stars.clamp(1.0, 5.0))
    }

    fn set_rating(&mut self, stars: u8) {
        let rating = usize::from(stars)
            .checked_sub(1)
            .and_then(|star| STARS.get(star));
        self.set_value(RATING, rating.copied().unwrap_or(0));
    }

    fn pictures(&self) -> Vec<Picture> {
        let read = |value: &Value| {
            let mut rest = Reader(&value.data);
            let kind = rest.number(1)? as u8;
            let size = rest.number(4)?;
            let mut word = || {
                let length = rest.0.chunks_exact(2).position(|unit| unit == [0, 0])?;
                rest.bytes(length * 2 + 2).map(text_of)
            };
            let (mime, description) = (word()?, word()?);
            let mut picture = Picture::unchecked(rest.bytes(size)?.to_vec())
                .mime_type(MimeType::from_str(&mime))
                .pic_type(PictureType::from_u8(kind));
            if !description.is_empty() {
                picture = picture.description(description);
            }
            Some(picture.build())
        };
        self.named(PICTURE).filter_map(read).collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.set(PICTURE, None);
        for picture in pictures {
            let mut data = vec![picture.pic_type().as_u8()];
            data.extend((picture.data().len() as u32).to_le_bytes());
            data.extend(text(
                picture.mime_type().map_or("image/png", MimeType::as_str),
            ));
            data.extend(text(picture.description().unwrap_or_default()));
            data.extend(picture.data());
            self.values.push(Value {
                of: None,
                name: PICTURE.to_owned(),
                kind: BYTES,
                data,
            });
        }
    }

    fn save(&self, file: &mut File, _: WriteOptions) -> std::result::Result<(), FileEncodingError> {
        let old = header(file)?;
        let (mut new, mut count, size) = self.header(&old)?;
        let is_same = new.len() == old.len();
        let more = if is_same || new.len() + START <= old.len() {
            0
        } else {
            new.len() + START + SPACE - old.len()
        };
        if !is_same {
            let space = old.len() + more - new.len() - START;
            new.extend(object(&PADDING, &vec![0; space]));
            count += 1;
        }
        let length = new.len() as u64;
        new[16..START].copy_from_slice(&length.to_le_bytes());
        new[START..START + 4].copy_from_slice(&count.to_le_bytes());
        if more > 0 {
            let more = more as u64;
            if let Some(at) = size {
                let size = number_at(&new, at, 8) + more;
                new[at..at + 8].copy_from_slice(&size.to_le_bytes());
            }
            shift(file, old.len() as u64, more)?;
        }
        file.rewind()?;
        file.write_all(&new)?;
        Ok(file.flush()?)
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;

    const DATA: &[u8] = b"the pictures and the sound";

    fn film() -> Vec<u8> {
        let mut about = vec![0; 80];
        about[40..48].copy_from_slice(&55_000_000_u64.to_le_bytes());
        about[56..64].copy_from_slice(&3000_u64.to_le_bytes());
        let mut video = [&VIDEO[..], &[0; 46]].concat();
        video[54 - 8..].fill(0);
        video.resize(54, 0);
        video.extend(640_u32.to_le_bytes());
        video.extend(360_u32.to_le_bytes());
        let mut sound = SOUND.to_vec();
        sound.resize(54 + 8, 0);
        sound.extend(16_000_u32.to_le_bytes());
        let extension = [0; EXTENSION_START];
        let old = Value {
            of: None,
            name: "WM/Kept".to_owned(),
            kind: 2,
            data: vec![1, 0, 0, 0],
        };
        let objects = [
            object(&FILE, &about),
            object(&EXTENSION, &extension),
            object(&STREAM, &video),
            object(&STREAM, &sound),
            object(&MORE, &values_data(&[&old])),
        ];
        let objects = objects.concat();
        let size = (HEADER_START + objects.len()) as u64;
        let start = [
            &HEADER[..],
            &size.to_le_bytes(),
            &5_u32.to_le_bytes(),
            &[1, 2],
        ];
        [&start.concat(), &objects, DATA].concat()
    }

    #[test]
    fn an_edit_is_read_back() {
        let folder = Folder::new("asf");
        let path = folder.file("film.wmv", &film());
        for artwork in [
            full().artwork,
            Some(crate::text::encode_base64(&[0xFF; 70_000])),
        ] {
            let edit = Edit {
                artwork: artwork.clone(),
                ..full()
            };
            write(&path, &edit).expect("written");
            let details = read(&path).expect("read");
            assert_eq!(details.title, "Title");
            assert_eq!(details.artist, "One; Two; Three");
            assert_eq!(details.genres, "Rock; Jazz");
            assert_eq!(details.comment, "Comment");
            assert_eq!(details.lyrics, "First\nSecond");
            assert_eq!((details.track, details.track_count), (3, 12));
            assert_eq!((details.disc, details.disc_count), (1, 2));
            assert_eq!((details.year, details.beats_per_minute), (1997, 120));
            assert_eq!(details.rating, Some(4.0));
            assert!(details.artwork == artwork);
            assert_eq!(
                (details.width, details.height, details.kbps),
                (640, 360, 128)
            );
            assert_eq!(details.duration_ms, 2500);
        }
        let data = std::fs::read(&path).expect("file");
        assert!(data.ends_with(DATA));
        let length = data.len();
        let size = number_at(&data, HEADER_START + START + 16, 8);
        assert_eq!(size as usize, length - film().len(), "it was 0 at first");
        let (asf, _) = super::read(&mut File::open(&path).expect("opens")).expect("read");
        assert_eq!(asf.first("WM/Kept").as_deref(), Some("1"));
        // The space that is left takes this.
        let title = Some("A somewhat longer title".to_owned());
        write(
            &path,
            &Edit {
                title,
                ..Edit::default()
            },
        )
        .expect("written");
        assert_eq!(std::fs::metadata(&path).expect("file").len(), length as u64);
    }

    #[test]
    fn the_rest_of_a_file_moves_whole() {
        let folder = Folder::new("shift");
        let data: Vec<u8> = (0..10_000_000_u32).map(|n| (n % 251) as u8).collect();
        let path = folder.file("a", &data);
        let mut file = super::super::open(&path, true).expect("opens");
        shift(&mut file, 100, 5000).expect("moved");
        let moved = std::fs::read(&path).expect("file");
        assert!(moved[..100] == data[..100] && moved[5100..] == data[100..]);
    }

    #[test]
    fn damage_is_an_error() {
        survives_damage("a.wmv", &film());
    }
}
