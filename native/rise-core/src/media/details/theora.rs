//! Ogg videos (`.ogv`): a stream of pictures and usually one of sound, each with comments of its
//! own in the pages at the start of the file. `lofty` only knows Ogg files with a single stream.

use std::fs::File;
use std::io::Result;
use std::ops::Range;

use lofty::config::{ParsingMode, WriteOptions};
use lofty::error::FileEncodingError;
use lofty::ogg::tag::VorbisComments;
use lofty::ogg::OggPictureStorage;
use lofty::picture::Picture;

use super::room::{bytes_at, damaged, length_of, no_room, replace, Patches};
use super::xiph::Xiph;
use super::{Fields, Number, Properties, Text};

const PAGE: &[u8; 4] = b"OggS";
/// The part of a page's header that is always there.
const HEADER: usize = 27;
/// The most pieces a page can hold, and the size of each but a packet's last.
const PIECES: usize = 255;
/// The most the comments beside the pictures can take. `FFmpeg` cannot play a film with more.
const MOST: usize = u16::MAX as usize;
const PICTURE: &str = "METADATA_BLOCK_PICTURE";
/// How much of the end to look through for the last page of a stream.
const TAIL: u64 = 256 * 1024;

/// What a page says about itself.
const CONTINUES: u8 = 1;
const IS_FIRST: u8 = 2;

const fn checksums() -> [u32; 256] {
    let mut table = [0; 256];
    let mut at = 0;
    while at < 256 {
        let mut sum = (at as u32) << 24;
        let mut bit = 0;
        while bit < 8 {
            sum = sum << 1 ^ if sum >> 31 == 1 { 0x04C1_1DB7 } else { 0 };
            bit += 1;
        }
        table[at] = sum;
        at += 1;
    }
    table
}

const CHECKSUMS: [u32; 256] = checksums();

/// Gives a page the checksum of what is in it.
fn seal(page: &mut [u8]) {
    page[22..26].fill(0);
    let sum = page.iter().fold(0_u32, |sum, byte| {
        sum << 8 ^ CHECKSUMS[usize::from((sum >> 24) as u8 ^ byte)]
    });
    page[22..26].copy_from_slice(&sum.to_le_bytes());
}

fn u32_at(data: &[u8], at: usize) -> Option<u32> {
    let bytes = data.get(at..at.checked_add(4)?)?;
    Some(u32::from_le_bytes(bytes.try_into().ok()?))
}

fn big(data: &[u8]) -> u32 {
    data.iter().fold(0, |n, byte| n << 8 | u32::from(*byte))
}

struct Page {
    whole: Range<u64>,
    data: Vec<u8>,
    /// Where what it holds starts, after the header.
    start: usize,
}

impl Page {
    /// The page at a place. None when there is none.
    fn read(file: &mut File, at: u64, length: u64) -> Result<Option<Self>> {
        if at + HEADER as u64 > length {
            return Ok(None);
        }
        let mut data = bytes_at(file, at..at + HEADER as u64)?;
        if !data.starts_with(PAGE) || data[4] != 0 {
            return Ok(None);
        }
        let start = HEADER + usize::from(data[HEADER - 1]);
        let sizes = at + HEADER as u64..at + start as u64;
        if sizes.end > length {
            return Ok(None);
        }
        data.extend(bytes_at(file, sizes.clone())?);
        let size: u64 = data[HEADER..].iter().map(|size| u64::from(*size)).sum();
        let whole = at..sizes.end + size;
        if whole.end > length {
            return Ok(None);
        }
        data.extend(bytes_at(file, sizes.end..whole.end)?);
        Ok(Some(Self { whole, data, start }))
    }

    fn is_first(&self) -> bool {
        self.data[5] & IS_FIRST != 0
    }

    fn serial(&self) -> [u8; 4] {
        [self.data[14], self.data[15], self.data[16], self.data[17]]
    }

    fn number(&self) -> u32 {
        u32_at(&self.data, 18).unwrap_or(0)
    }

    /// The page with another number.
    fn moved(mut self, by: u32) -> Vec<u8> {
        let number = self.number().wrapping_add(by);
        self.data[18..22].copy_from_slice(&number.to_le_bytes());
        seal(&mut self.data);
        self.data
    }

    /// Adds what it holds to packets, of which the last may go on in the next page. Whether
    /// `count` of them are whole now.
    fn add_to(
        &self,
        packets: &mut Vec<Vec<u8>>,
        is_whole: &mut bool,
        count: usize,
    ) -> Result<bool> {
        let mut at = self.start;
        for size in &self.data[HEADER..self.start] {
            if *is_whole {
                if packets.len() == count {
                    return Err(damaged("the comments share a page with the pictures"));
                }
                packets.push(Vec::new());
            }
            let end = at + usize::from(*size);
            if let Some(packet) = packets.last_mut() {
                packet.extend(&self.data[at..end]);
            }
            *is_whole = *size < 255;
            at = end;
        }
        Ok(*is_whole && packets.len() == count)
    }
}

/// Puts packets in pages of their own. There are more than `pages` only when they do not fit.
fn paged(serial: [u8; 4], first: u32, packets: &[Vec<u8>], pages: usize) -> Vec<Vec<u8>> {
    // Every piece, and whether it goes on from the one before.
    let pieces: Vec<(&[u8], bool)> = packets
        .iter()
        .flat_map(|packet| {
            (0..=packet.len() / 255).map(|n| {
                let end = packet.len().min((n + 1) * 255);
                (&packet[n * 255..end], n > 0)
            })
        })
        .collect();
    let count = pages.clamp(pieces.len().div_ceil(PIECES), pieces.len().max(1));
    let page = |n: usize| {
        let pieces = &pieces[pieces.len() * n / count..pieces.len() * (n + 1) / count];
        let flags = match pieces.first() {
            Some((_, true)) => CONTINUES,
            _ => 0,
        };
        // Says so when no packet ends in it.
        let has_end = pieces.iter().any(|(piece, _)| piece.len() < 255);
        let position = if has_end { 0 } else { u64::MAX };
        let number = first.wrapping_add(n as u32);
        let mut page = [&PAGE[..], &[0, flags], &position.to_le_bytes(), &serial].concat();
        page.extend(number.to_le_bytes());
        page.extend([0; 4]);
        page.push(pieces.len() as u8);
        page.extend(pieces.iter().map(|(piece, _)| piece.len() as u8));
        page.extend(pieces.iter().flat_map(|(piece, _)| *piece));
        seal(&mut page);
        page
    };
    (0..count).map(page).collect()
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Kind {
    Pictures,
    Vorbis,
    Opus,
}

impl Kind {
    fn of(first: &[u8]) -> Option<Self> {
        if first.starts_with(b"\x80theora") {
            Some(Self::Pictures)
        } else if first.starts_with(b"\x01vorbis") {
            Some(Self::Vorbis)
        } else if first.starts_with(b"OpusHead") {
            Some(Self::Opus)
        } else {
            None
        }
    }

    /// How the packet with the comments starts.
    fn start(self) -> &'static [u8] {
        match self {
            Self::Pictures => b"\x81theora",
            Self::Vorbis => b"\x03vorbis",
            Self::Opus => b"OpusTags",
        }
    }

    /// How many packets come before what it plays, after the first.
    fn packets(self) -> usize {
        match self {
            Self::Opus => 1,
            _ => 2,
        }
    }
}

struct Stream {
    serial: [u8; 4],
    kind: Kind,
    about: Vec<u8>,
    /// The one with the comments, and with what decoding needs.
    packets: Vec<Vec<u8>>,
    is_whole: bool,
    is_done: bool,
    pages: usize,
    first_page: u32,
}

/// The start of a file, up to what it plays.
struct Start {
    streams: Vec<Stream>,
    /// In order: the first page with a stream's comments, or a page that is something else.
    order: Vec<Part>,
    whole: Range<u64>,
}

enum Part {
    Comments(usize),
    Other(Page),
}

impl Start {
    /// None when it is no Ogg video.
    fn read(file: &mut File) -> Result<Option<Self>> {
        let length = length_of(file)?;
        let mut streams: Vec<Stream> = Vec::new();
        let mut at = 0;
        let mut next = Page::read(file, at, length)?;
        while let Some(page) = next.take_if(|page| page.is_first()) {
            at = page.whole.end;
            let about = &page.data[page.start..];
            if let Some(kind) = Kind::of(about) {
                streams.push(Stream {
                    serial: page.serial(),
                    kind,
                    about: about.to_vec(),
                    packets: Vec::new(),
                    is_whole: true,
                    is_done: false,
                    pages: 0,
                    first_page: 0,
                });
            }
            next = Page::read(file, at, length)?;
        }
        if !streams.iter().any(|stream| stream.kind == Kind::Pictures) {
            return Ok(None);
        }
        let from = at;
        let mut order = Vec::new();
        while streams.iter().any(|stream| !stream.is_done) {
            let page = next.ok_or_else(|| damaged("a stream has no comments"))?;
            at = page.whole.end;
            let place = streams
                .iter()
                .position(|s| s.serial == page.serial() && !s.is_done);
            if let Some(place) = place {
                let stream = &mut streams[place];
                if stream.pages == 0 {
                    stream.first_page = page.number();
                    order.push(Part::Comments(place));
                }
                stream.pages += 1;
                let count = stream.kind.packets();
                stream.is_done = page.add_to(&mut stream.packets, &mut stream.is_whole, count)?;
            } else {
                order.push(Part::Other(page));
            }
            next = Page::read(file, at, length)?;
        }
        Ok(Some(Self {
            streams,
            order,
            whole: from..at,
        }))
    }
}

struct Comments {
    serial: [u8; 4],
    kind: Kind,
    tag: Xiph,
    /// What is not `NAME=value`, which is kept.
    others: Vec<Vec<u8>>,
}

impl Comments {
    fn read(stream: &Stream) -> Option<Self> {
        let mut data = stream.packets.first()?.strip_prefix(stream.kind.start())?;
        let mut take = |length: Option<usize>| {
            let length = match length {
                Some(length) => length,
                None => {
                    let length = u32_at(data, 0)?;
                    data = &data[4..];
                    usize::try_from(length).ok()?
                }
            };
            let (taken, rest) = data.split_at_checked(length)?;
            data = rest;
            Some(taken)
        };
        let mut tag = VorbisComments::new();
        tag.set_vendor(String::from_utf8_lossy(take(None)?).into_owned());
        let count = u32_at(take(Some(4))?, 0)?;
        let mut others = Vec::new();
        for _ in 0..count {
            let comment = take(None)?;
            let pair = std::str::from_utf8(comment).ok();
            match pair.and_then(|text| text.split_once('=')) {
                Some((name, value)) if name.eq_ignore_ascii_case(PICTURE) => {
                    let mode = ParsingMode::Relaxed;
                    match Picture::from_flac_bytes(value.as_bytes(), true, mode) {
                        Ok((picture, information)) => {
                            // Only fails to work out what is given here.
                            let _ = tag.insert_picture(picture, Some(information));
                        }
                        Err(_) => others.push(comment.to_vec()),
                    }
                }
                Some((name, value)) => {
                    let before = tag.items().len();
                    tag.push(name.to_owned(), value.to_owned());
                    if tag.items().len() == before {
                        others.push(comment.to_vec());
                    }
                }
                None => others.push(comment.to_vec()),
            }
        }
        Some(Self {
            serial: stream.serial,
            kind: stream.kind,
            tag: Xiph(tag),
            others,
        })
    }

    fn packet(&self) -> Vec<u8> {
        let tag = &self.tag.0;
        let items = tag.items().map(|(name, value)| format!("{name}={value}"));
        let mut all: Vec<Vec<u8>> = items.map(String::into_bytes).collect();
        for (picture, information) in tag.pictures() {
            let data = picture.as_flac_bytes(*information, true);
            all.push([PICTURE.as_bytes(), b"=", &data].concat());
        }
        all.extend(self.others.iter().cloned());
        let length = |data: &[u8]| (data.len() as u32).to_le_bytes();
        let vendor = tag.vendor().as_bytes();
        let mut packet = [self.kind.start(), &length(vendor), vendor].concat();
        packet.extend((all.len() as u32).to_le_bytes());
        for comment in all {
            packet.extend(length(&comment));
            packet.extend(comment);
        }
        if self.kind == Kind::Vorbis {
            // Says that this was the end.
            packet.push(1);
        }
        packet
    }
}

/// The comments of every stream, which are kept alike. Programs differ in which they show.
pub(super) struct Theora(Vec<Comments>);

/// None when it is no Ogg video.
pub(super) fn read(file: &mut File) -> Result<Option<(Theora, Properties)>> {
    let Some(start) = Start::read(file)? else {
        return Ok(None);
    };
    let comments: Option<_> = start.streams.iter().map(Comments::read).collect();
    let comments = comments.ok_or_else(|| damaged("the comments cannot be read"))?;
    let properties = properties(file, &start)?;
    Ok(Some((Theora(comments), properties)))
}

fn properties(file: &mut File, start: &Start) -> Result<Properties> {
    let length = length_of(file)?;
    let from = length.saturating_sub(TAIL).max(start.whole.end.min(length));
    let tail = bytes_at(file, from..length)?;
    let mut properties = Properties::default();
    for stream in &start.streams {
        let about = &stream.about;
        let mut pages = memchr::memmem::rfind_iter(&tail, PAGE).map(|at| &tail[at..]);
        let position = pages.find_map(|page| {
            let position = u64::from_le_bytes(page.get(6..14)?.try_into().ok()?);
            (page.get(14..18)? == stream.serial && position != u64::MAX).then_some(position)
        });
        // How far it is, and how much of that goes in a second.
        let (position, rate, unit) = match stream.kind {
            Kind::Pictures if about.len() >= 42 => {
                properties.width = big(&about[14..17]);
                properties.height = big(&about[17..20]);
                // The number of the last whole picture, and how many came after it.
                let shift = big(&about[40..42]) >> 5 & 31;
                let frames = position.map(|p| (p >> shift) + (p & ((1 << shift) - 1)));
                (frames, big(&about[22..26]), big(&about[26..30]))
            }
            Kind::Vorbis => {
                let kbps = u32_at(about, 20).and_then(|rate| i32::try_from(rate).ok());
                properties.kbps = kbps.map_or(0, |rate| rate.max(0) as u32 / 1000);
                (position, u32_at(about, 12).unwrap_or(0), 1)
            }
            Kind::Opus => (position, 48_000, 1),
            Kind::Pictures => (None, 0, 0),
        };
        let duration = position
            .and_then(|position| position.checked_mul(1000 * u64::from(unit)))
            .and_then(|duration| duration.checked_div(rate.into()));
        properties.duration_ms = properties.duration_ms.max(duration.unwrap_or(0));
    }
    Ok(properties)
}

/// Gives the pages of a stream after `at` other numbers.
fn renumber(file: &mut File, mut at: u64, serial: [u8; 4], by: u32) -> Result<()> {
    let length = length_of(file)?;
    while at < length {
        if let Some(page) = Page::read(file, at, length)? {
            let whole = page.whole.clone();
            at = whole.end;
            // Another part of the file may use the same name for a stream of its own.
            if page.serial() == serial {
                if page.is_first() {
                    break;
                }
                let mut patches = Patches::default();
                patches.add(whole.start, page.moved(by));
                patches.write(file)?;
            }
        } else {
            // Skips what is damaged.
            let part = bytes_at(file, at + 1..(at + 1 + TAIL).min(length))?;
            at += match memchr::memmem::find(&part, PAGE) {
                Some(place) => 1 + place as u64,
                None => (part.len() as u64).saturating_sub(3).max(1),
            };
        }
    }
    Ok(())
}

impl Theora {
    fn write(&self, file: &mut File) -> Result<()> {
        let start = Start::read(file)?.ok_or_else(|| damaged("there is no video"))?;
        let mut new = Vec::new();
        // How much further on the later pages of each stream are.
        let mut moved = Vec::new();
        for part in start.order {
            match part {
                Part::Comments(place) => {
                    let stream = &start.streams[place];
                    let mut packets = stream.packets.clone();
                    if let Some(comments) = self.0.iter().find(|c| c.serial == stream.serial) {
                        packets[0] = comments.packet();
                        if stream.kind == Kind::Pictures && packets[0].len() > MOST {
                            return Err(no_room());
                        }
                    }
                    let pages = paged(stream.serial, stream.first_page, &packets, stream.pages);
                    moved.push((
                        stream.serial,
                        (pages.len() as u32).wrapping_sub(stream.pages as u32),
                    ));
                    new.extend(pages.concat());
                }
                Part::Other(page) => {
                    let by = moved.iter().find(|(serial, _)| *serial == page.serial());
                    new.extend(match by {
                        Some((_, by)) if *by != 0 => page.moved(*by),
                        _ => page.data,
                    });
                }
            }
        }
        for (serial, by) in moved.into_iter().filter(|(_, by)| *by != 0) {
            renumber(file, start.whole.end, serial, by)?;
        }
        replace(file, start.whole, &new)
    }

    fn first<T>(&self, get: impl Fn(&Xiph) -> T, is_there: impl Fn(&T) -> bool) -> Option<T> {
        self.0.iter().map(|c| get(&c.tag)).find(is_there)
    }
}

impl Fields for Theora {
    fn text(&self, field: Text) -> Vec<String> {
        let is_there = |v: &Vec<String>| v.iter().any(|text| !text.trim().is_empty());
        self.first(|tag| tag.text(field), is_there)
            .unwrap_or_default()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        for comments in &mut self.0 {
            comments.tag.set_text(field, values);
        }
    }

    fn number(&self, field: Number) -> u32 {
        self.first(|tag| tag.number(field), |n| *n > 0).unwrap_or(0)
    }

    fn set_number(&mut self, field: Number, value: u32) {
        for comments in &mut self.0 {
            comments.tag.set_number(field, value);
        }
    }

    fn rating(&self) -> Option<f64> {
        self.first(Fields::rating, Option::is_some).flatten()
    }

    fn set_rating(&mut self, stars: u8) {
        for comments in &mut self.0 {
            comments.tag.set_rating(stars);
        }
    }

    fn pictures(&self) -> Vec<Picture> {
        self.first(Fields::pictures, |p| !p.is_empty())
            .unwrap_or_default()
    }

    /// Only one gets them, as they are large: the sound, when there is one.
    fn set_pictures(&mut self, pictures: &[Picture]) {
        let sound = self.0.iter().position(|c| c.kind != Kind::Pictures);
        for (place, comments) in self.0.iter_mut().enumerate() {
            let is_it = place == sound.unwrap_or(0);
            comments
                .tag
                .set_pictures(if is_it { pictures } else { &[] });
        }
    }

    fn save(&self, file: &mut File, _: WriteOptions) -> std::result::Result<(), FileEncodingError> {
        Ok(self.write(file)?)
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;
    use crate::text::encode_base64;

    const FILM: [u8; 4] = *b"film";
    const SOUND: [u8; 4] = *b"snd ";
    const NOTES: [u8; 4] = *b"note";

    fn page(serial: [u8; 4], number: u32, flags: u8, position: u64, packet: &[u8]) -> Vec<u8> {
        let mut page = paged(serial, number, &[packet.to_vec()], 1).remove(0);
        page[5] = flags;
        page[6..14].copy_from_slice(&position.to_le_bytes());
        seal(&mut page);
        page
    }

    fn comments(kind: Kind, items: &[&str]) -> Vec<u8> {
        let mut tag = VorbisComments::new();
        tag.set_vendor("maker".to_owned());
        let mut others = Vec::new();
        for item in items {
            match item.split_once('=') {
                Some((name, value)) => tag.push(name.to_owned(), value.to_owned()),
                None => others.push(item.as_bytes().to_vec()),
            }
        }
        let tag = Xiph(tag);
        let serial = FILM;
        Comments {
            serial,
            kind,
            tag,
            others,
        }
        .packet()
    }

    /// Two seconds of 320x240, with the streams' pages in between each other.
    fn film() -> Vec<u8> {
        let mut pictures = b"\x80theora\x03\x02\x01\0\x14\0\x0F".to_vec();
        pictures.extend([0, 1, 0x40, 0, 0, 0xF0, 0, 0]);
        pictures.extend([
            0, 0, 0, 25, 0, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0xC0,
        ]);
        let mut sound = b"\x01vorbis\0\0\0\0\x02".to_vec();
        sound.extend(44_100_u32.to_le_bytes());
        sound.extend([0; 4]);
        sound.extend(128_000_u32.to_le_bytes());
        sound.extend([0; 5]);
        let setup = |start: &[u8]| [start, &[7; 600]].concat();
        let film = [
            comments(Kind::Pictures, &["TITLE=Old", "odd one"]),
            setup(b"\x82theora"),
        ];
        let sounds = [comments(Kind::Vorbis, &["ENCODER=x"]), setup(b"\x05vorbis")];
        [
            page(FILM, 0, IS_FIRST, 0, &pictures),
            page(SOUND, 0, IS_FIRST, 0, &sound),
            page(NOTES, 0, IS_FIRST, 0, b"fishead"),
            paged(FILM, 1, &film, 1).concat(),
            page(NOTES, 1, 0, 0, b"fisbone"),
            paged(SOUND, 1, &sounds, 2).concat(),
            page(FILM, 2, 0, 1 << 6, b"picture"),
            page(SOUND, 3, 0, 44_100, b"sound"),
            page(SOUND, 4, 4, 88_200, b"more"),
            page(FILM, 3, 4, 1 << 6 | 49, b"pictures"),
        ]
        .concat()
    }

    /// Every page's stream and number, all of which are whole and in order.
    fn pages(data: &[u8]) -> Vec<([u8; 4], Vec<u8>)> {
        let folder = Folder::new(&format!("pages{}", data.len()));
        let path = folder.file("a.ogv", data);
        let mut file = super::super::open(&path, false).expect("opens");
        let mut all = Vec::new();
        let (mut at, mut numbers) = (0, std::collections::HashMap::new());
        while at < data.len() as u64 {
            let page = Page::read(&mut file, at, data.len() as u64);
            let page = page.expect("reads").expect("a page");
            let mut sealed = page.data.clone();
            seal(&mut sealed);
            assert_eq!(sealed, page.data, "the checksum at {at}");
            let number = numbers.entry(page.serial()).or_insert(0);
            assert_eq!(page.number(), *number, "the number at {at}");
            *number += 1;
            at = page.whole.end;
            all.push((page.serial(), page.data[page.start..].to_vec()));
        }
        all
    }

    #[test]
    fn a_checksum_is_right() {
        // The first page of a file that oggenc made.
        let mut page = b"OggS\0\x02\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\x01\x01a".to_vec();
        seal(&mut page);
        let sum = u32_at(&page, 22).expect("there");
        // Worked out one bit at a time.
        let mut slow = 0_u32;
        page[22..26].fill(0);
        for byte in &page {
            slow ^= u32::from(*byte) << 24;
            for _ in 0..8 {
                let bit = slow >> 31;
                slow = (slow << 1) ^ (bit * 0x04C1_1DB7);
            }
        }
        assert_eq!(sum, slow);
    }

    #[test]
    fn an_edit_goes_to_every_stream_and_leaves_the_rest() {
        let folder = Folder::new("ogv");
        let path = folder.file("a.ogv", &film());
        let before = read(&path).expect("read");
        assert_eq!((before.title.as_str(), before.duration_ms), ("Old", 2000));
        assert_eq!((before.width, before.height, before.kbps), (320, 240, 128));
        write(&path, &full()).expect("written");
        let after = read(&path).expect("read");
        assert_eq!(after.artist, "One; Two; Three");
        assert_eq!((after.year, after.track, after.track_count), (1997, 3, 12));
        assert_eq!((after.rating, after.artwork), (Some(4.0), full().artwork));
        assert_eq!(after.duration_ms, 2000);
        let data = std::fs::read(&path).expect("file");
        let has = |text: &[u8]| memchr::memmem::find_iter(&data, text).count();
        assert_eq!(
            (has(b"TITLE=Title"), has(b"odd one"), has(b"ENCODER=x")),
            (2, 1, 1)
        );
        let (old, new) = (pages(&film()), pages(&data));
        assert_eq!(old[old.len() - 4..], new[new.len() - 4..]);
        assert_eq!(old[4], new[4], "what is not known stays where it was");
    }

    #[test]
    fn a_large_picture_moves_what_follows_and_back() {
        let folder = Folder::new("ogvlarge");
        let path = folder.file("a.ogv", &film());
        let picture: Vec<u8> = (0..300_000_u32).map(|n| (n % 253) as u8).collect();
        let artwork = |data: &[u8]| Edit {
            artwork: Some(encode_base64(data)),
            ..Edit::default()
        };
        write(&path, &artwork(&picture)).expect("written");
        let with = read(&path).expect("read");
        assert_eq!(with.artwork, artwork(&picture).artwork);
        let data = std::fs::read(&path).expect("file");
        let (old, new) = (pages(&film()), pages(&data));
        assert!(new.len() > old.len() + 4);
        assert_eq!(old[old.len() - 4..], new[new.len() - 4..]);
        write(&path, &artwork(&[])).expect("written");
        let without = std::fs::read(&path).expect("file");
        assert!(without.len() < film().len() + 1000);
        pages(&without);
        assert_eq!(read(&path).expect("read").title, "Old");
    }

    #[test]
    fn comments_that_would_stop_the_film_are_refused() {
        let folder = Folder::new("ogvlong");
        let path = folder.file("a.ogv", &film());
        let long = Edit {
            lyrics: Some("la ".repeat(30_000)),
            ..Edit::default()
        };
        assert!(write(&path, &long).is_err());
        assert!(std::fs::read(&path).expect("file") == film());
    }

    #[test]
    fn damage_is_an_error() {
        survives_damage("a.ogv", &film());
    }
}
