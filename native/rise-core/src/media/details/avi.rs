//! AVI. It has the short list of information that WAV files also have, and, for what that cannot
//! hold, an ID3v2 tag in a chunk.

use std::fs::File;
use std::io::Result;
use std::ops::Range;

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::picture::Picture;

use super::id3::Id3;
use super::room::{bytes_at, damaged, length_of, no_room, Patches, Room};
use super::{leading_number, Fields, Number, Properties, Text, BETWEEN};

type Name = [u8; 4];

const FILE: Name = *b"RIFF";
const LIST: Name = *b"LIST";
const JUNK: Name = *b"JUNK";
const TAG: Name = *b"id3 ";
const INFORMATION: Name = *b"INFO";
/// The name and the size of a chunk.
const START: u64 = 8;

/// A chunk right in the file, by the name of the list when it is one.
struct Part {
    name: Name,
    whole: Range<u64>,
    data: Range<u64>,
}

struct Parts {
    all: Vec<Part>,
    /// The end, when nothing comes after it.
    end: Option<u64>,
}

fn number(data: &[u8], at: usize) -> u32 {
    let bytes = data.get(at..at + 4).and_then(|b| b.try_into().ok());
    bytes.map_or(0, u32::from_le_bytes)
}

fn short(data: &[u8], at: usize) -> u32 {
    number(
        &[data.get(at..at + 2).unwrap_or(&[0, 0]), &[0, 0]].concat(),
        0,
    )
}

fn name_at(data: &[u8], at: usize) -> Name {
    let bytes = data.get(at..at + 4).and_then(|b| b.try_into().ok());
    bytes.unwrap_or_default()
}

impl Parts {
    fn find(file: &mut File) -> Result<Self> {
        let length = length_of(file)?;
        let start = bytes_at(file, 0..12)?;
        if name_at(&start, 0) != FILE {
            return Err(damaged("not an AVI file"));
        }
        let end = START + u64::from(number(&start, 4));
        let mut all = Vec::new();
        let mut at = 12;
        while at + START <= end.min(length) {
            let header = bytes_at(file, at..at + START)?;
            let mut name = name_at(&header, 0);
            let mut data = at + START..at + START + u64::from(number(&header, 4));
            let next = data.end + data.end % 2;
            if data.end > length {
                break;
            }
            if name == LIST && data.end - data.start >= 4 {
                name = name_at(&bytes_at(file, data.start..data.start + 4)?, 0);
                data.start += 4;
            }
            let whole = at..next;
            all.push(Part { name, whole, data });
            at = next;
        }
        Ok(Self {
            all,
            end: (end == length && at == end).then_some(end),
        })
    }

    fn read(&self, file: &mut File, name: Name) -> Result<Option<Vec<u8>>> {
        let part = self.all.iter().find(|part| part.name == name);
        part.map(|part| bytes_at(file, part.data.clone()))
            .transpose()
    }

    /// Replaces a chunk. An empty one goes away.
    fn replace(&self, file: &mut File, name: Name, data: &[u8]) -> Result<()> {
        let holes = self.all.iter().filter(|p| p.name == name || p.name == JUNK);
        let holes = holes.map(|part| part.whole.clone()).collect();
        let mut room = Room::new(holes, START, self.end);
        let mut patches = Patches::default();
        if !data.is_empty() {
            let chunk = if name == INFORMATION {
                chunk(LIST, &[&name, data].concat())
            } else {
                chunk(name, data)
            };
            patches.add(room.take(chunk.len() as u64)?, chunk);
        }
        if let Some(end) = room.end {
            let size = u32::try_from(end - START).map_err(|_| no_room())?;
            patches.add(4, size.to_le_bytes().to_vec());
            patches.length = Some(end);
        }
        for hole in room.left() {
            let empty = usize::try_from(hole.end - hole.start - START).map_err(|_| no_room())?;
            patches.add(hole.start, chunk(JUNK, &vec![0; empty]));
        }
        patches.write(file)
    }
}

fn chunk(name: Name, data: &[u8]) -> Vec<u8> {
    let mut all = [&name[..], &(data.len() as u32).to_le_bytes(), data].concat();
    if data.len() % 2 == 1 {
        all.push(0);
    }
    all
}

/// The chunks in some bytes, as far as they are whole.
fn chunks(data: &[u8]) -> Vec<(Name, Vec<u8>)> {
    let mut all = Vec::new();
    let mut rest = data;
    while rest.len() >= 8 {
        let size = number(rest, 4) as usize;
        let Some(data) = rest.get(8..size.saturating_add(8)) else {
            break;
        };
        all.push((name_at(rest, 0), data.to_vec()));
        rest = rest.get(8 + size + size % 2..).unwrap_or_default();
    }
    all
}

pub(super) fn is_avi(start: &[u8]) -> bool {
    start.starts_with(&FILE) && name_at(start, 8) == *b"AVI "
}

/// The tags, the one that holds more first.
pub(super) fn read(
    file: &mut File,
    is_new: bool,
) -> Result<(Option<Tag>, Option<Information>, Properties)> {
    let parts = Parts::find(file)?;
    let mut properties = Properties::default();
    for (name, data) in chunks(&parts.read(file, *b"hdrl")?.unwrap_or_default()) {
        match &name {
            b"avih" => {
                properties.width = number(&data, 32);
                properties.height = number(&data, 36);
                let length = u64::from(number(&data, 0)) * u64::from(number(&data, 16));
                properties.duration_ms = properties.duration_ms.max(length / 1000);
            }
            b"LIST" if name_at(&data, 0) == *b"strl" => {
                let parts = chunks(&data[4..]);
                let find = |name| parts.iter().find(|(n, _)| *n == name).map(|(_, data)| data);
                let Some(about) = find(*b"strh") else {
                    continue;
                };
                let (scale, rate) = (number(about, 20), number(about, 24));
                if name_at(about, 0) == *b"vids" && rate > 0 {
                    let length = u64::from(number(about, 32)) * u64::from(scale) * 1000;
                    // More exact than the time of a picture in whole microseconds.
                    properties.duration_ms = length / u64::from(rate);
                } else if name_at(about, 0) == *b"auds" && properties.kbps == 0 {
                    let format = find(*b"strf").filter(|format| short(format, 0) != 0);
                    properties.kbps = format.map_or(0, |format| number(format, 8) / 125);
                }
            }
            _ => {}
        }
    }
    let tag = parts.read(file, TAG)?;
    let tag = match tag.and_then(|data| Id3::parse(&data)) {
        Some(tag) => Some(Tag(tag)),
        None => is_new.then(|| Tag(Id3::new())),
    };
    let information = match parts.read(file, INFORMATION)? {
        Some(data) => Some(Information(chunks(&data))),
        None => is_new.then(Information::default),
    };
    Ok((tag, information, properties))
}

/// The ID3v2 tag in its chunk.
pub(super) struct Tag(Id3);

impl Fields for Tag {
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
        let data = self.0.data(options)?;
        Ok(Parts::find(file)?.replace(file, TAG, &data)?)
    }
}

#[derive(Default)]
pub(super) struct Information(Vec<(Name, Vec<u8>)>);

const ARTIST: Name = *b"IART";
/// Who plays, in files that have the artist for that of the album.
const PERFORMER: Name = *b"ISTR";
const YEAR: Name = *b"ICRD";
const TRACK: [Name; 2] = [*b"IPRT", *b"ITRK"];

const TITLE: [Name; 1] = [*b"INAM"];
const COMPOSER: [Name; 2] = [*b"IWRI", *b"IMUS"];
const ALBUM: [Name; 1] = [*b"IPRD"];
const GENRE: [Name; 1] = [*b"IGNR"];
const COPYRIGHT: [Name; 1] = [*b"ICOP"];
const COMMENT: [Name; 1] = [*b"ICMT"];
const PRODUCER: [Name; 1] = [*b"IPRO"];
const STUDIO: [Name; 1] = [*b"ISTD"];
const ENCODED_BY: [Name; 1] = [*b"ITCH"];
const KEYWORDS: [Name; 1] = [*b"IKEY"];

/// The first is the one to write when there is none.
fn names(field: Text) -> &'static [Name] {
    match field {
        Text::Title => &TITLE,
        Text::Composers => &COMPOSER,
        Text::Album => &ALBUM,
        Text::Genres => &GENRE,
        Text::Copyright => &COPYRIGHT,
        Text::Comment => &COMMENT,
        Text::Producers => &PRODUCER,
        Text::Publisher => &STUDIO,
        Text::EncodedBy => &ENCODED_BY,
        Text::Keywords => &KEYWORDS,
        _ => &[],
    }
}

/// UTF-8, or else what older programs on Windows wrote.
fn text_of(data: &[u8]) -> String {
    let end = data.iter().position(|b| *b == 0).unwrap_or(data.len());
    let data = &data[..end];
    match std::str::from_utf8(data) {
        Ok(text) => text.to_owned(),
        Err(_) => data.iter().map(|b| char::from(*b)).collect(),
    }
}

impl Information {
    fn has(&self, name: Name) -> bool {
        self.0.iter().any(|(n, _)| *n == name)
    }

    fn get(&self, name: Name) -> Vec<String> {
        let all = self.0.iter().filter(|(n, _)| *n == name);
        all.map(|(_, data)| text_of(data)).collect()
    }

    fn set(&mut self, name: Name, value: &str) {
        let place = self.0.iter().position(|(n, _)| *n == name);
        self.0.retain(|(n, _)| *n != name);
        if !value.is_empty() {
            let place = place.unwrap_or(self.0.len()).min(self.0.len());
            self.0
                .insert(place, (name, [value.as_bytes(), &[0]].concat()));
        }
    }

    /// The artist moves to make place for that of the album, and back.
    fn set_people(&mut self, performers: &str, album_artists: &str) {
        if album_artists.is_empty() {
            self.set(PERFORMER, "");
            return self.set(ARTIST, performers);
        }
        self.set(PERFORMER, performers);
        self.set(ARTIST, album_artists);
        if performers.is_empty() {
            // Without it, the artist would be who plays.
            self.0.push((PERFORMER, vec![0]));
        }
    }

    fn set_first_of(&mut self, names: &[Name], value: &str) {
        let name = names.iter().find(|name| self.has(**name)).or(names.first());
        if let Some(name) = name.copied() {
            names
                .iter()
                .filter(|n| **n != name)
                .for_each(|n| self.set(*n, ""));
            self.set(name, value);
        }
    }
}

impl Fields for Information {
    fn text(&self, field: Text) -> Vec<String> {
        let has_performer = self.has(PERFORMER);
        let values = match field {
            Text::Performers if has_performer => self.get(PERFORMER),
            Text::Performers => self.get(ARTIST),
            Text::AlbumArtists if has_performer => self.get(ARTIST),
            _ => {
                let mut all = names(field).iter().map(|name| self.get(*name));
                all.find(|values| !values.is_empty()).unwrap_or_default()
            }
        };
        if !field.is_list() {
            return values.into_iter().take(1).collect();
        }
        let parts = values.iter().flat_map(|value| value.split(';'));
        parts.map(|part| part.trim().to_owned()).collect()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        let text = values.join(BETWEEN);
        match field {
            Text::Performers => {
                let album_artists = self.text(Text::AlbumArtists).join(BETWEEN);
                self.set_people(&text, &album_artists);
            }
            Text::AlbumArtists => {
                let performers = self.text(Text::Performers).join(BETWEEN);
                self.set_people(&performers, &text);
            }
            _ => self.set_first_of(names(field), &text),
        }
    }

    fn number(&self, field: Number) -> u32 {
        let first = |name| {
            self.get(name)
                .first()
                .map_or(0, |text| leading_number(text))
        };
        match field {
            Number::Year => first(YEAR),
            Number::Track => TRACK.map(first).into_iter().find(|n| *n > 0).unwrap_or(0),
            _ => 0,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let text = if value > 0 {
            value.to_string()
        } else {
            String::new()
        };
        match field {
            Number::Year => self.set(YEAR, &text),
            Number::Track => self.set_first_of(&TRACK, &text),
            _ => {}
        }
    }

    fn save(&self, file: &mut File, _: WriteOptions) -> std::result::Result<(), FileEncodingError> {
        let data: Vec<u8> = self
            .0
            .iter()
            .flat_map(|(n, data)| chunk(*n, data))
            .collect();
        Ok(Parts::find(file)?.replace(file, INFORMATION, &data)?)
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;

    /// A film with this much empty space, and one more part when it is a long one.
    fn film(space: usize, is_long: bool) -> Vec<u8> {
        let numbers = |all: &[u32]| all.iter().flat_map(|n| n.to_le_bytes()).collect::<Vec<_>>();
        let about = numbers(&[40_000, 0, 0, 0, 50, 0, 1, 0, 640, 360]);
        let stream = [b"vidsH264".to_vec(), numbers(&[0, 0, 0, 1, 25, 0, 50])].concat();
        let sound = [b"auds\0\0\0\0".to_vec(), numbers(&[0, 0, 0, 1, 25, 0, 50])].concat();
        let format = numbers(&[85, 44_100, 16_000]);
        let stream = [&b"strl"[..], &chunk(*b"strh", &stream)].concat();
        let sound = [
            &b"strl"[..],
            &chunk(*b"strh", &sound),
            &chunk(*b"strf", &format),
        ]
        .concat();
        let header = [
            &b"hdrl"[..],
            &chunk(*b"avih", &about),
            &chunk(LIST, &stream),
            &chunk(LIST, &sound),
        ];
        let parts = [
            b"AVI ".to_vec(),
            chunk(LIST, &header.concat()),
            chunk(JUNK, &vec![0; space]),
            chunk(LIST, b"movipictures"),
        ];
        let mut file = chunk(FILE, &parts.concat());
        if is_long {
            file.extend(chunk(FILE, b"AVIXmore"));
        }
        file
    }

    #[test]
    fn an_edit_is_read_back() {
        let folder = Folder::new("avi");
        for space in [0, 20_000] {
            let film = film(space, false);
            let path = folder.file("film.avi", &film);
            write(&path, &full()).expect("written");
            let details = read(&path).expect("read");
            assert_eq!(details.title, "Title");
            assert_eq!(details.subtitle, "Subtitle");
            assert_eq!(details.artist, "One; Two; Three");
            assert_eq!(details.album_artist, "Various");
            assert_eq!((details.track, details.track_count), (3, 12));
            assert_eq!(details.rating, Some(4.0));
            assert_eq!(details.artwork, full().artwork);
            assert_eq!(
                (details.width, details.height, details.kbps),
                (640, 360, 128)
            );
            assert_eq!(details.duration_ms, 2000);
            let data = std::fs::read(&path).expect("file");
            let pictures = |data: &[u8]| data.windows(8).position(|d| d == b"pictures");
            assert_eq!(pictures(&data), pictures(&film));
            assert_eq!(number(&data, 4) as usize + 8, data.len());
            assert_eq!(data.len() == film.len(), space > 0);
            let own = [&b"INAM\x06\0\0\0"[..], b"Title\0"].concat();
            assert!(data.windows(own.len()).any(|d| d == own));
        }
    }

    #[test]
    fn a_long_film_only_takes_what_fits() {
        let folder = Folder::new("avix");
        let path = folder.file("film.avi", &film(400, true));
        let title = Some("Title".to_owned());
        write(
            &path,
            &Edit {
                title,
                ..Edit::default()
            },
        )
        .expect("written");
        let before = std::fs::read(&path).expect("file");
        let title = Some("x".repeat(500));
        assert!(write(
            &path,
            &Edit {
                title,
                ..Edit::default()
            }
        )
        .is_err());
        assert!(std::fs::read(&path).expect("file") == before);
        assert_eq!(read(&path).expect("read").title, "Title");
    }

    #[test]
    fn the_artist_makes_place_for_that_of_the_album() {
        let mut all = Information(vec![(ARTIST, b"One\0".to_vec())]);
        let set = |all: &mut Information, field, value: &str| {
            let values: Vec<_> = value.split_terminator(';').map(str::to_owned).collect();
            all.set_text(field, &values);
        };
        let people = |all: &Information| {
            let text = |field| all.text(field).concat();
            (text(Text::Performers), text(Text::AlbumArtists))
        };
        let are = |one: &str, band: &str| (one.to_owned(), band.to_owned());
        set(&mut all, Text::AlbumArtists, "Band");
        assert_eq!(people(&all), are("One", "Band"));
        assert_eq!(all.get(ARTIST), ["Band"]);
        set(&mut all, Text::Performers, "");
        assert_eq!(people(&all), are("", "Band"));
        set(&mut all, Text::AlbumArtists, "");
        assert_eq!(people(&all), are("", ""));
    }

    #[test]
    fn damage_is_an_error() {
        survives_damage("a.avi", &film(30, false));
    }
}
