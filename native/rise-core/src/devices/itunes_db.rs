//! The database an iPod keeps of what is on it. Records are tagged (`mhbd`, `mhit`) and carry their
//! own sizes.

use serde::Serialize;

use crate::text::is_blank;

const VIDEO: u32 = 0x02;
const MUSIC_VIDEO: u32 = 0x20;
const TV_SHOW: u32 = 0x40;

/// Every record starts with its tag, the size of its header and its whole size.
const RECORD_START: usize = 12;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum Category {
    Music,
    Movie,
    TvShow,
}

/// A song or video in the database.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Entry {
    pub title: String,
    pub artist: String,
    pub album: String,
    pub show: String,
    /// Where it is, with a colon between folders.
    pub location: String,
    pub duration_ms: u32,
    pub size: u32,
    pub category: Category,
}

/// A record, with everything that is in it.
#[derive(Clone, Copy)]
struct Record<'a> {
    data: &'a [u8],
    header: usize,
}

impl<'a> Record<'a> {
    /// The record at the start of `data`, when it is this one and all of it is there.
    fn at(data: &'a [u8], tag: &[u8; 4]) -> Option<Self> {
        if !data.starts_with(tag) {
            return None;
        }
        let header = usize::try_from(number(data, 4)?).ok()?;
        let total = usize::try_from(number(data, 8)?).ok()?;
        let is_whole = header >= RECORD_START && total >= header;
        let data = data.get(..total).filter(|_| is_whole)?;
        Some(Self { data, header })
    }

    /// The same for the lists, which have a count where the others have their whole size.
    fn list(data: &'a [u8], tag: &[u8; 4]) -> Option<(u32, &'a [u8])> {
        if !data.starts_with(tag) {
            return None;
        }
        let header = usize::try_from(number(data, 4)?).ok()?;
        let count = number(data, 8)?;
        let items = data.get(header..).filter(|_| header >= RECORD_START)?;
        Some((count, items))
    }

    /// A number of the header, or 0 in a database too old to have it.
    fn field(self, offset: usize) -> u32 {
        let header = &self.data[..self.header];
        number(header, offset).unwrap_or(0)
    }

    fn content(self) -> &'a [u8] {
        &self.data[self.header..]
    }

    /// The text records inside, by their type.
    fn strings(self) -> impl Iterator<Item = (u32, String)> + 'a {
        let count = number(self.data, 12).unwrap_or(0);
        records(self.content(), b"mhod")
            .take(usize::try_from(count).unwrap_or(usize::MAX))
            .map(|record| (record.kind(), record.string()))
    }

    fn kind(self) -> u32 {
        number(self.data, 12).unwrap_or(0)
    }

    fn string(self) -> String {
        const TEXT_START: usize = 16;
        const UTF8: u32 = 2;
        let content = self.content();
        let text = number(content, 4)
            .and_then(|length| usize::try_from(length).ok())
            .and_then(|length| content.get(TEXT_START..TEXT_START.checked_add(length)?));
        match (text, number(content, 8)) {
            (Some(text), Some(UTF8)) => String::from_utf8_lossy(text).into_owned(),
            (Some(text), _) => wide(text),
            (None, _) => String::new(),
        }
    }
}

fn number(data: &[u8], offset: usize) -> Option<u32> {
    let bytes = data.get(offset..offset.checked_add(4)?)?;
    Some(u32::from_le_bytes(bytes.try_into().ok()?))
}

fn wide(text: &[u8]) -> String {
    let units: Vec<u16> = text
        .chunks_exact(2)
        .map(|unit| u16::from_le_bytes([unit[0], unit[1]]))
        .collect();
    String::from_utf16_lossy(&units)
}

/// The records one after another in `data`, up to the first that is something else or damaged.
fn records<'a>(mut data: &'a [u8], tag: &'a [u8; 4]) -> impl Iterator<Item = Record<'a>> {
    std::iter::from_fn(move || {
        let record = Record::at(data, tag)?;
        data = &data[record.data.len()..];
        Some(record)
    })
}

fn sections(database: &[u8]) -> impl Iterator<Item = Record<'_>> {
    let content = Record::at(database, b"mhbd").map_or(&[][..], Record::content);
    records(content, b"mhsd")
}

/// Everything in the database that has a file.
pub fn entries(database: &[u8]) -> Vec<Entry> {
    const TRACKS: u32 = 1;
    let list = sections(database)
        .find(|section| section.kind() == TRACKS)
        .and_then(|section| Record::list(section.content(), b"mhlt"));
    let Some((count, items)) = list else {
        return Vec::new();
    };
    records(items, b"mhit")
        .take(usize::try_from(count).unwrap_or(usize::MAX))
        .filter_map(read_entry)
        .collect()
}

fn read_entry(item: Record<'_>) -> Option<Entry> {
    let mut entry = Entry {
        title: String::new(),
        artist: String::new(),
        album: String::new(),
        show: String::new(),
        location: String::new(),
        duration_ms: item.field(0x28),
        size: item.field(0x24),
        category: Category::Music,
    };
    for (kind, text) in item.strings() {
        match kind {
            1 => entry.title = text,
            2 => entry.location = text,
            3 => entry.album = text,
            4 => entry.artist = text,
            18 => entry.show = text,
            _ => {}
        }
    }
    if is_blank(&entry.location) {
        return None;
    }
    let file = entry.location.rsplit(':').next().unwrap_or_default();
    let (name, extension) = file.rsplit_once('.').unwrap_or((file, ""));
    let is_video_file = ["mp4", "m4v", "mov"]
        .iter()
        .any(|video| extension.eq_ignore_ascii_case(video));
    let media = item.field(0xD0);
    entry.category = if media & TV_SHOW != 0 || !is_blank(&entry.show) {
        Category::TvShow
    } else if media & (VIDEO | MUSIC_VIDEO) != 0 || media == 0 && is_video_file {
        Category::Movie
    } else {
        Category::Music
    };
    if is_blank(&entry.title) {
        entry.title = name.to_owned();
    }
    Some(entry)
}

/// The name of the playlist with everything in it, which is the iPod's own.
pub fn device_name(database: &[u8]) -> Option<String> {
    sections(database)
        .filter(|section| matches!(section.kind(), 2 | 3))
        .filter_map(|section| {
            let (count, lists) = Record::list(section.content(), b"mhlp")?;
            let first = Record::at(lists, b"mhyp").filter(|_| count > 0)?;
            let name = first.strings().find(|(kind, _)| *kind == 1)?.1;
            Some(name).filter(|name| !is_blank(name))
        })
        .next()
}

/// The name in the `DeviceInfo` file, which is at its start and ends with a zero.
pub fn device_info_name(file: &[u8]) -> String {
    const MOST_BYTES: usize = 512;
    let name = wide(&file[..file.len().min(MOST_BYTES)]);
    name.split('\0')
        .next()
        .unwrap_or_default()
        .trim()
        .to_owned()
}

/// `file` with another name in it. What follows the name is cleared.
pub fn with_device_name(file: &[u8], name: &str) -> Vec<u8> {
    const LEAST_BYTES: usize = 512;
    let mut changed = vec![0; file.len().max(LEAST_BYTES)];
    let room = changed.len() - 2;
    let name = name.trim().encode_utf16().flat_map(u16::to_le_bytes);
    for (place, byte) in changed.iter_mut().take(room / 2 * 2).zip(name) {
        *place = byte;
    }
    changed
}

#[cfg(test)]
pub(super) mod tests {
    use super::*;

    fn put(data: &mut [u8], offset: usize, value: usize) {
        let value = u32::try_from(value).expect("a small number");
        data[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
    }

    fn record(tag: &[u8; 4], header: usize, content: &[u8]) -> Vec<u8> {
        let mut data = vec![0; header];
        data[..4].copy_from_slice(tag);
        data.extend_from_slice(content);
        let total = data.len();
        put(&mut data, 4, header);
        put(&mut data, 8, total);
        data
    }

    fn string(kind: usize, text: &str) -> Vec<u8> {
        let text: Vec<u8> = text.encode_utf16().flat_map(u16::to_le_bytes).collect();
        let mut content = vec![0; 16];
        put(&mut content, 0, 1);
        put(&mut content, 4, text.len());
        put(&mut content, 8, 1);
        content.extend(text);
        let mut data = record(b"mhod", 24, &content);
        put(&mut data, 12, kind);
        data
    }

    pub fn track(media: usize, size: usize, strings: &[(usize, &str)]) -> Vec<u8> {
        let content: Vec<u8> = strings.iter().flat_map(|(k, t)| string(*k, t)).collect();
        let mut data = record(b"mhit", 0xD8, &content);
        put(&mut data, 12, strings.len());
        put(&mut data, 0x24, size);
        put(&mut data, 0x28, 215_000);
        put(&mut data, 0xD0, media);
        data
    }

    fn list(tag: &[u8; 4], items: &[Vec<u8>]) -> Vec<u8> {
        let mut data = record(tag, 12, &items.concat());
        put(&mut data, 8, items.len());
        data
    }

    fn section(kind: usize, content: &[u8]) -> Vec<u8> {
        let mut data = record(b"mhsd", 16, content);
        put(&mut data, 12, kind);
        data
    }

    pub fn database(tracks: &[Vec<u8>], name: &str) -> Vec<u8> {
        let mut playlist = record(b"mhyp", 16, &string(1, name));
        put(&mut playlist, 12, 1);
        let playlists = section(2, &list(b"mhlp", &[playlist]));
        let tracks = section(1, &list(b"mhlt", tracks));
        record(b"mhbd", 16, &[tracks, playlists].concat())
    }

    #[test]
    fn tracks_are_read_by_kind() {
        let songs = [
            track(
                1,
                9,
                &[
                    (1, "Around the World"),
                    (2, ":iPod_Control:Music:F00:ABCD.mp3"),
                    (3, "Homework"),
                    (4, "Daft Punk"),
                ],
            ),
            track(2, 0, &[(1, "Interstella 5555"), (2, ":F01:MOVIE.m4v")]),
            track(0x40, 0, &[(1, "Pilot"), (2, ":F02:EP01.m4v"), (18, "Show")]),
            track(0, 0, &[(2, ":F03:Clip.MOV")]),
            track(1, 0, &[(1, "Has no file")]),
        ];
        let database = database(&songs, "My iPod");
        let entries = entries(&database);
        let kinds: Vec<_> = entries.iter().map(|e| e.category).collect();
        assert_eq!(
            kinds,
            [
                Category::Music,
                Category::Movie,
                Category::TvShow,
                Category::Movie
            ]
        );
        assert_eq!(entries[0].title, "Around the World");
        assert_eq!(entries[0].artist, "Daft Punk");
        assert_eq!(entries[0].album, "Homework");
        assert_eq!((entries[0].size, entries[0].duration_ms), (9, 215_000));
        assert_eq!(entries[2].show, "Show");
        assert_eq!(entries[3].title, "Clip");
        assert_eq!(device_name(&database).as_deref(), Some("My iPod"));
    }

    #[test]
    fn a_damaged_database_gives_what_can_be_read() {
        let whole = database(&[track(1, 0, &[(2, ":a.mp3")])], "iPod");
        for length in 0..whole.len() {
            assert!(entries(&whole[..length]).is_empty());
            assert_eq!(device_name(&whole[..length]), None);
        }
        // Any byte can be wrong.
        for place in 0..whole.len() {
            let mut damaged = whole.clone();
            damaged[place] = 0xFF;
            let _ = (entries(&damaged), device_name(&damaged));
        }
    }

    #[test]
    fn a_name_is_written_as_it_is_read() {
        let long = vec![7; 600];
        for (file, size) in [(&[][..], 512), (&long[..], 600)] {
            let changed = with_device_name(file, " Kitchen iPod ");
            assert_eq!(changed.len(), size);
            assert_eq!(device_info_name(&changed), "Kitchen iPod");
        }
        let endless = with_device_name(&[], &"x".repeat(1000));
        assert_eq!(endless[510..], [0, 0]);
        assert_eq!(device_info_name(&[1]), "");
    }
}
