//! Matroska and `WebM`. Tags are trees of named texts, each for a level: a song, the album it is on,
//! or the whole file.

use std::fs::File;
use std::io::{Read, Result, Seek, SeekFrom};
use std::ops::Range;

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::picture::{MimeType, Picture, PictureType};

use super::room::{bytes_at, damaged, length_of, no_room, Patches, Room};
use super::{
    filled, leading_number, pair_of, pair_text, stars_of, Fields, Number, Properties, Text, BETWEEN,
};

pub(super) const START: [u8; 4] = [0x1A, 0x45, 0xDF, 0xA3];

pub(super) const SEGMENT: u32 = 0x1853_8067;
pub(super) const SEEK_HEAD: u32 = 0x114D_9B74;
pub(super) const SEEK: u32 = 0x4DBB;
pub(super) const SEEK_ID: u32 = 0x53AB;
pub(super) const SEEK_POSITION: u32 = 0x53AC;
pub(super) const CLUSTER: u32 = 0x1F43_B675;
pub(super) const VOID: u32 = 0xEC;
pub(super) const CHECKSUM: u32 = 0xBF;
pub(super) const INFO: u32 = 0x1549_A966;
const INFO_TITLE: u32 = 0x7BA9;
const INFO_DURATION: u32 = 0x4489;
pub(super) const INFO_SCALE: u32 = 0x2A_D7B1;
pub(super) const TRACKS: u32 = 0x1654_AE6B;
pub(super) const TRACK: u32 = 0xAE;
const VIDEO: u32 = 0xE0;
const PIXEL_WIDTH: u32 = 0xB0;
const PIXEL_HEIGHT: u32 = 0xBA;
pub(super) const TAGS: u32 = 0x1254_C367;
pub(super) const TAG: u32 = 0x7373;
pub(super) const TARGETS: u32 = 0x63C0;
const TARGET_LEVEL: u32 = 0x68CA;
/// Of a track, an edition, a chapter and an attached file.
const TARGET_PARTS: [u32; 4] = [0x63C5, 0x63C9, 0x63C4, 0x63C6];
const SIMPLE: u32 = 0x67C8;
const NAME: u32 = 0x45A3;
const TEXT: u32 = 0x4487;
const ATTACHMENTS: u32 = 0x1941_A469;
const ATTACHED: u32 = 0x61A7;
const FILE_DESCRIPTION: u32 = 0x467E;
const FILE_NAME: u32 = 0x466E;
const FILE_TYPE: u32 = 0x4660;
const FILE_DATA: u32 = 0x465C;
const FILE_NUMBER: u32 = 0x46AE;

const SONG: u64 = 30;
const PART: u64 = 40;
const ALBUM: u64 = 50;
const VOLUME: u64 = 60;
const COLLECTION: u64 = 70;

/// The least a `Void` takes up.
const LEAST: u64 = 2;

pub(super) type Element = (u32, Vec<u8>);

/// A number that starts with its own width. An id keeps the bit that tells it.
pub(super) fn number(data: &[u8], keep: bool) -> Option<(u64, usize)> {
    let first = *data.first()?;
    let width = first.leading_zeros() as usize + 1;
    if width > 8 {
        return None;
    }
    let rest = data.get(1..width)?;
    let first = if keep || width == 8 {
        first
    } else {
        first & (0xFF >> width)
    };
    let first = if width == 8 && !keep {
        0
    } else {
        u64::from(first)
    };
    let value = rest.iter().fold(first, |n, b| n << 8 | u64::from(*b));
    Some((value, width))
}

/// The id, the size and the length of a header. No size is one that was not known when writing.
fn header(data: &[u8]) -> Option<(u32, Option<u64>, usize)> {
    let (id, id_width) = number(data, true)?;
    let (size, width) = number(&data[id_width..], false)?;
    let is_known = size != (1 << (7 * width)) - 1;
    Some((
        u32::try_from(id).ok()?,
        is_known.then_some(size),
        id_width + width,
    ))
}

pub(super) fn children(data: &[u8]) -> Result<Vec<Element>> {
    let mut all = Vec::new();
    let mut rest = data;
    while !rest.is_empty() {
        let part = header(rest).and_then(|(id, size, start)| {
            let end = usize::try_from(size?).ok()?.checked_add(start)?;
            Some((id, rest.get(start..end)?, end))
        });
        let (id, part, end) = part.ok_or_else(|| damaged("an element does not fit"))?;
        all.push((id, part.to_vec()));
        rest = &rest[end..];
    }
    Ok(all)
}

pub(super) fn child(elements: &[Element], id: u32) -> Option<&[u8]> {
    let found = elements.iter().find(|(i, _)| *i == id);
    found.map(|(_, data)| data.as_slice())
}

pub(super) fn unsigned(data: &[u8]) -> u64 {
    data.iter().fold(0, |n, b| n << 8 | u64::from(*b))
}

pub(super) fn string(data: &[u8]) -> String {
    let text = String::from_utf8_lossy(data);
    text.trim_end_matches('\0').to_owned()
}

/// A size in this many bytes, or None when it does not fit.
pub(super) fn sized(size: u64, width: usize) -> Option<Vec<u8>> {
    let fits = size < (1 << (7 * width)) - 1;
    let marked = size | 1 << (7 * width);
    fits.then(|| marked.to_be_bytes()[8 - width..].to_vec())
}

pub(super) fn element(id: u32, data: &[u8]) -> Vec<u8> {
    let mut all = id_bytes(id);
    let size = (1..=8).find_map(|width| sized(data.len() as u64, width));
    all.extend(size.unwrap_or_default());
    all.extend(data);
    all
}

pub(super) fn elements(all: &[Element]) -> Vec<u8> {
    all.iter()
        .flat_map(|(id, data)| element(*id, data))
        .collect()
}

pub(super) fn id_bytes(id: u32) -> Vec<u8> {
    let bytes = id.to_be_bytes();
    bytes[id.leading_zeros() as usize / 8..].to_vec()
}

/// Empty space of exactly this length, of at least [`LEAST`].
pub(super) fn void(length: u64) -> Vec<u8> {
    let width: usize = if length <= 128 { 1 } else { 8 };
    let empty = length.saturating_sub(1 + width as u64);
    let mut all = vec![VOID as u8];
    all.extend(sized(empty, width).unwrap_or_default());
    all.resize(usize::try_from(length).unwrap_or(all.len()), 0);
    all
}

/// An element right in the segment.
struct Part {
    id: u32,
    whole: Range<u64>,
    data: u64,
}

/// What nearly everything in the file is in.
struct Segment {
    /// Where its size is, and in how many bytes.
    size: Range<u64>,
    is_sized: bool,
    data: u64,
    end: u64,
    /// Without those that hold pictures and sound.
    parts: Vec<Part>,
    /// Whether some of the file was passed over, as a part does not say where it ends.
    is_open: bool,
}

pub(super) fn header_at(file: &mut File, at: u64) -> Result<Option<(u32, Option<u64>, usize)>> {
    file.seek(SeekFrom::Start(at))?;
    let mut data = Vec::new();
    file.take(12).read_to_end(&mut data)?;
    Ok(header(&data))
}

impl Segment {
    fn find(file: &mut File) -> Result<Self> {
        let length = length_of(file)?;
        let missing = || damaged("there is no segment");
        let mut at = 0;
        let (width, size) = loop {
            let (id, size, width) = header_at(file, at)?.ok_or_else(missing)?;
            if id == SEGMENT {
                break (width as u64, size);
            }
            at += width as u64 + size.ok_or_else(missing)?;
        };
        let data = at + width;
        let mut segment = Self {
            size: at + 4..data,
            is_sized: size.is_some(),
            data,
            end: size.map_or(length, |size| data.saturating_add(size)),
            parts: Vec::new(),
            is_open: false,
        };
        segment.walk(file, segment.end.min(length))?;
        Ok(segment)
    }

    fn walk(&mut self, file: &mut File, end: u64) -> Result<()> {
        let mut at = self.data;
        while at < end {
            let Some((id, size, width)) = header_at(file, at)? else {
                self.is_open = true;
                break;
            };
            let data = at + width as u64;
            let next = size.map(|size| data.saturating_add(size));
            let Some(next) = next.filter(|next| *next <= end) else {
                // What comes after is only found when the list at the start tells where.
                self.is_open = true;
                let known = self.seeks(file)?.into_iter().map(|(_, place)| place);
                match known.filter(|place| *place > at && *place < end).min() {
                    Some(place) => at = place,
                    None => break,
                }
                continue;
            };
            if id != CLUSTER {
                self.parts.push(Part {
                    id,
                    whole: at..next,
                    data,
                });
            }
            at = next;
        }
        Ok(())
    }

    /// Each part with one of these ids, without its header.
    fn read(&self, file: &mut File, id: u32) -> Result<Vec<Vec<u8>>> {
        let parts = self.parts.iter().filter(|part| part.id == id);
        parts
            .map(|part| bytes_at(file, part.data..part.whole.end))
            .collect()
    }

    /// Where the file says its parts are. It is itself in several parts at times.
    fn seeks(&self, file: &mut File) -> Result<Vec<(u32, u64)>> {
        let mut all = Vec::new();
        for list in self.read(file, SEEK_HEAD)? {
            for (_, seek) in children(&list)?.iter().filter(|(id, _)| *id == SEEK) {
                let seek = children(seek)?;
                let id = child(&seek, SEEK_ID).map(unsigned);
                let place = child(&seek, SEEK_POSITION).map(unsigned);
                if let (Some(Ok(id)), Some(place)) = (id.map(u32::try_from), place) {
                    all.push((id, self.data.saturating_add(place)));
                }
            }
        }
        Ok(all)
    }

    /// The list of where parts are, with places of this many bytes at least.
    fn seek_head(&self, seeks: &[(u32, u64)], width: usize) -> Vec<u8> {
        let seek = |(id, place): &(u32, u64)| {
            let place = (place - self.data).to_be_bytes();
            let zeros = place.iter().take_while(|b| **b == 0).count();
            let place = &place[zeros.min(8 - width)..];
            let parts = [
                element(SEEK_ID, &id_bytes(*id)),
                element(SEEK_POSITION, place),
            ];
            element(SEEK, &parts.concat())
        };
        element(SEEK_HEAD, &seeks.iter().flat_map(seek).collect::<Vec<_>>())
    }

    /// Replaces parts of the file. An empty one goes away.
    fn replace(&self, file: &mut File, parts: &[(u32, Vec<u8>)]) -> Result<()> {
        let is_replaced = |id| parts.iter().any(|(i, _)| *i == id);
        let old_seeks = self.seeks(file)?;
        let first = self.parts.iter().position(|part| part.id == SEEK_HEAD);
        // The list at the start stays there, with the space that is after it.
        let list = first.map(|first| {
            let list = self.parts[first].whole.clone();
            let after = self.parts.get(first + 1);
            let after = after.filter(|p| p.id == VOID && p.whole.start == list.end);
            list.start..after.map_or(list.end, |space| space.whole.end)
        });
        let is_in_list = |part: &Part| {
            let start = part.whole.start;
            list.as_ref().is_some_and(|list| list.contains(&start))
        };
        let holes = self.parts.iter().filter(|part| {
            // A checksum of everything would no longer be right.
            let is_free = matches!(part.id, VOID | CHECKSUM | SEEK_HEAD) || is_replaced(part.id);
            is_free && !is_in_list(part)
        });
        let holes = holes.map(|part| part.whole.clone()).collect();
        let can_grow = self.end == length_of(file)? && (!self.is_open || first.is_some());
        let mut room = Room::new(holes, LEAST, can_grow.then_some(self.end));

        let mut patches = Patches::default();
        let mut seeks: Vec<_> = old_seeks
            .into_iter()
            .filter(|(id, _)| *id != SEEK_HEAD && !is_replaced(*id))
            .collect();
        for (id, data) in parts.iter().filter(|(_, data)| !data.is_empty()) {
            let part = element(*id, data);
            let place = room.take(part.len() as u64)?;
            seeks.push((*id, place));
            patches.add(place, part);
        }
        if let Some(list) = list {
            let size = list.end - list.start;
            let fits = |head: &Vec<u8>| {
                let length = head.len() as u64;
                size == length || size >= length + LEAST
            };
            let head = |seeks: &[(u32, u64)]| {
                let mut widths = (1..=8).map(|width| self.seek_head(seeks, width));
                widths.find(fits)
            };
            let head = match head(&seeks) {
                Some(head) => head,
                // Another list at the end has them all, and this one tells where that is.
                None => {
                    let all = self.seek_head(&seeks, 1);
                    let place = room.take(all.len() as u64)?;
                    patches.add(place, all);
                    head(&[(SEEK_HEAD, place)]).ok_or_else(no_room)?
                }
            };
            let left = size - head.len() as u64;
            let after = list.start + head.len() as u64;
            patches.add(list.start, head);
            if left > 0 {
                patches.add(after, void(left));
            }
        }
        if let Some(end) = room.end.filter(|end| *end != self.end) {
            if self.is_sized {
                let width = usize::try_from(self.size.end - self.size.start).unwrap_or(0);
                let size = sized(end - self.data, width).ok_or_else(no_room)?;
                patches.add(self.size.start, size);
            }
            patches.length = Some(end);
        }
        for hole in room.left() {
            patches.add(hole.start, void(hole.end - hole.start));
        }
        patches.write(file)
    }
}

/// One text, with everything that came with it.
struct Simple {
    name: String,
    text: String,
    data: Vec<u8>,
}

impl Simple {
    fn new(name: &str, text: &str) -> Self {
        let parts = [
            element(NAME, name.as_bytes()),
            element(TEXT, text.as_bytes()),
        ];
        Self {
            name: name.to_owned(),
            text: text.to_owned(),
            data: parts.concat(),
        }
    }

    fn is_one_of(&self, names: &[&str]) -> bool {
        names
            .iter()
            .any(|name| self.name.eq_ignore_ascii_case(name))
    }
}

struct Tag {
    level: u64,
    /// Whether it is not about one track, chapter or attached file.
    is_whole: bool,
    /// All but the texts.
    other: Vec<Element>,
    texts: Vec<Simple>,
}

impl Tag {
    fn new(level: u64) -> Self {
        // What is not said is the level of an album, or of a film.
        let level_of = match level {
            ALBUM => Vec::new(),
            _ => element(TARGET_LEVEL, &[level as u8]),
        };
        Self {
            level,
            is_whole: true,
            other: vec![(TARGETS, level_of)],
            texts: Vec::new(),
        }
    }

    fn read(data: &[u8]) -> Result<Self> {
        let (texts, mut other): (Vec<_>, Vec<_>) = children(data)?
            .into_iter()
            .partition(|(id, _)| *id == SIMPLE);
        other.retain(|(id, _)| !matches!(*id, VOID | CHECKSUM));
        let targets = children(child(&other, TARGETS).unwrap_or_default())?;
        let part = |(id, data): &Element| TARGET_PARTS.contains(id) && unsigned(data) != 0;
        let simple = |(_, data): Element| {
            let parts = children(&data)?;
            let text = |id| child(&parts, id).map(string).unwrap_or_default();
            Ok(Simple {
                name: text(NAME),
                text: text(TEXT),
                data,
            })
        };
        Ok(Self {
            level: child(&targets, TARGET_LEVEL).map_or(ALBUM, unsigned),
            is_whole: !targets.iter().any(part),
            texts: texts.into_iter().map(simple).collect::<Result<_>>()?,
            other,
        })
    }

    fn data(&self) -> Vec<u8> {
        let texts = self
            .texts
            .iter()
            .flat_map(|text| element(SIMPLE, &text.data));
        elements(&self.other).into_iter().chain(texts).collect()
    }

    fn get(&self, names: &[&str]) -> Vec<String> {
        let mut by_name = names.iter().map(|name| {
            let all = self.texts.iter().filter(|text| text.is_one_of(&[name]));
            filled(all.map(|text| text.text.clone()).collect())
        });
        by_name.find(|texts| !texts.is_empty()).unwrap_or_default()
    }

    fn has(&self, names: &[&str]) -> bool {
        !self.get(names).is_empty()
    }

    fn remove(&mut self, names: &[&str]) {
        self.texts.retain(|text| !text.is_one_of(names));
    }

    /// Replaces the first of these that is there, or adds the very first.
    fn set(&mut self, names: &[&str], text: &str) {
        if text.is_empty() {
            return self.remove(names);
        }
        let name = names.iter().find(|name| self.has(&[name]));
        if let Some(name) = name.or(names.first()) {
            let place = self.texts.iter().position(|text| text.is_one_of(&[name]));
            self.remove(&[name]);
            let place = place.unwrap_or(self.texts.len()).min(self.texts.len());
            self.texts.insert(place, Simple::new(name, text));
        }
    }
}

const ARTIST: &[&str] = &["ARTIST"];
/// Several, who can each have a role.
const ACTOR: &[&str] = &["ACTOR"];
/// Who plays, for programs that use the artist for that of the album.
const PERFORMER: &[&str] = &["PERFORMER"];
const ALBUM_ARTIST: &[&str] = &["ALBUM_ARTIST", "ALBUMARTIST"];
const TITLE: &[&str] = &["TITLE"];
const ALBUM_TITLE: &[&str] = &["ALBUM"];
const NUMBER: &[&str] = &["PART_NUMBER"];
const TOTAL: &[&str] = &["TOTAL_PARTS"];
const DISC: &[&str] = &["DISC", "DISCNUMBER"];
const RATING: &[&str] = &["RATING"];
const PEOPLE_AND_ALBUM: &[&str] = &[];

fn names(field: Text) -> &'static [&'static str] {
    match field {
        Text::Title => TITLE,
        Text::Subtitle => &["SUBTITLE"],
        Text::Description => &["SUMMARY", "DESCRIPTION", "SYNOPSIS"],
        Text::Comment => &["COMMENT"],
        Text::Composers => &["COMPOSER"],
        Text::Conductor => &["CONDUCTOR"],
        Text::Genres => &["GENRE"],
        Text::Grouping => &["GROUPING"],
        Text::Copyright => &["COPYRIGHT"],
        Text::Lyrics => &["LYRICS"],
        Text::Directors => &["DIRECTOR"],
        Text::Producers => &["PRODUCER"],
        Text::Writers => &["WRITTEN_BY", "SCREENPLAY_BY", "WRITER"],
        Text::Publisher => &["PUBLISHER", "PRODUCTION_STUDIO", "LABEL"],
        Text::EncodedBy => &["ENCODED_BY"],
        Text::AgeRating => &["LAW_RATING", "CONTENT_RATING"],
        Text::Keywords => &["KEYWORDS"],
        Text::Show => &["SHOW", "TVSHOW"],
        Text::Network => &["NETWORK"],
        // These depend on what else there is.
        Text::Performers | Text::AlbumArtists | Text::Album => PEOPLE_AND_ALBUM,
    }
}

const YEAR: &[&str] = &["DATE_RECORDED", "DATE_RELEASED", "DATE", "YEAR"];
const TEMPO: &[&str] = &["BPM"];
const SEASON: &[&str] = &["SEASON_NUMBER", "SEASON"];
const EPISODE: &[&str] = &["EPISODE_SORT", "EPISODE"];

#[derive(Default)]
pub(super) struct Matroska {
    is_video: bool,
    info: Option<Vec<Element>>,
    tags: Vec<Tag>,
    attached: Vec<Element>,
    are_tags_changed: bool,
    is_info_changed: bool,
    are_pictures_changed: bool,
}

pub(super) fn read(file: &mut File) -> Result<(Matroska, Properties)> {
    let segment = Segment::find(file)?;
    let mut all = Matroska::default();
    let mut properties = Properties::default();
    if let Some(info) = segment.read(file, INFO)?.first() {
        let info = children(info)?;
        let scale = child(&info, INFO_SCALE).map_or(1_000_000, unsigned);
        let duration = match child(&info, INFO_DURATION) {
            Some(data) if data.len() == 4 => f32::from_bits(unsigned(data) as u32).into(),
            Some(data) if data.len() == 8 => f64::from_bits(unsigned(data)),
            _ => 0.0,
        };
        properties.duration_ms = (duration * scale as f64 / 1e6).round() as u64;
        all.info = Some(info);
    }
    for tracks in segment.read(file, TRACKS)? {
        for (_, track) in children(&tracks)?.iter().filter(|(id, _)| *id == TRACK) {
            let track = children(track)?;
            let Some(video) = child(&track, VIDEO).filter(|_| !all.is_video) else {
                continue;
            };
            let video = children(video)?;
            let size = |id| child(&video, id).map_or(0, |data| unsigned(data) as u32);
            all.is_video = true;
            (properties.width, properties.height) = (size(PIXEL_WIDTH), size(PIXEL_HEIGHT));
        }
    }
    if !all.is_video {
        properties.set_kbps(length_of(file)?);
    }
    for tags in segment.read(file, TAGS)? {
        for (_, tag) in children(&tags)?.iter().filter(|(id, _)| *id == TAG) {
            all.tags.push(Tag::read(tag)?);
        }
    }
    for attached in segment.read(file, ATTACHMENTS)? {
        let files = children(&attached)?;
        all.attached
            .extend(files.into_iter().filter(|(id, _)| *id == ATTACHED));
    }
    Ok((all, properties))
}

impl Matroska {
    fn at_level(&self, level: u64) -> Option<usize> {
        let is_it = |tag: &Tag| tag.is_whole && tag.level == level;
        self.tags.iter().position(is_it)
    }

    /// The tag of the song or the film itself.
    fn main(&self) -> Option<usize> {
        let levels = if self.is_video {
            [ALBUM, SONG]
        } else {
            [SONG, ALBUM]
        };
        levels.into_iter().find_map(|level| self.at_level(level))
    }

    /// The tag of the album, when the song has one of its own.
    fn album(&self) -> Option<usize> {
        let is_song = self
            .main()
            .is_some_and(|main| self.tags[main].level == SONG);
        self.at_level(ALBUM).filter(|_| is_song)
    }

    fn is_song(&self) -> bool {
        self.main()
            .is_some_and(|main| self.tags[main].level == SONG)
    }

    fn get(&self, place: Option<usize>, names: &[&str]) -> Vec<String> {
        place.map_or_else(Vec::new, |place| self.tags[place].get(names))
    }

    fn first(&self, place: Option<usize>, names: &[&str]) -> Option<String> {
        self.get(place, names).into_iter().next()
    }

    fn main_mut(&mut self) -> &mut Tag {
        let place = self.main();
        self.level_mut(place, ALBUM)
    }

    fn level_mut(&mut self, place: Option<usize>, level: u64) -> &mut Tag {
        self.are_tags_changed = true;
        let place = place.unwrap_or_else(|| {
            self.tags.push(Tag::new(level));
            self.tags.len() - 1
        });
        &mut self.tags[place]
    }

    fn remove(&mut self, level: u64, names: &[&str]) {
        if let Some(place) = self.at_level(level) {
            self.are_tags_changed = true;
            self.tags[place].remove(names);
        }
    }

    /// Whether the artist is that of the album.
    fn has_performer(&self) -> bool {
        self.main()
            .is_some_and(|main| self.tags[main].has(PERFORMER))
    }

    fn album_artists(&self) -> Vec<String> {
        let main = self.main();
        let own = self.get(main, ALBUM_ARTIST);
        if !own.is_empty() {
            own
        } else if self.is_song() {
            self.get(self.album(), ARTIST)
        } else if self.has_performer() {
            self.get(main, ARTIST)
        } else {
            self.get(self.at_level(COLLECTION), ARTIST)
        }
    }

    fn set_album_artists(&mut self, text: &str) {
        let main = self.main();
        let has_own = !self.get(main, ALBUM_ARTIST).is_empty();
        let collection = self.at_level(COLLECTION);
        if self.is_song() && !has_own {
            let album = self.album();
            self.level_mut(album, ALBUM).set(ARTIST, text);
        } else if self.has_performer() && !has_own {
            self.main_mut().set(ARTIST, text);
        } else if !has_own && !self.get(collection, ARTIST).is_empty() {
            self.level_mut(collection, COLLECTION).set(ARTIST, text);
        } else {
            self.main_mut().set(ALBUM_ARTIST, text);
        }
    }

    fn set_performers(&mut self, values: &[String]) {
        let album_artists = self.album_artists().join(BETWEEN);
        let has_performer = self.has_performer();
        let main = self.main_mut();
        if main.has(ACTOR) {
            // Whoever stays keeps their role.
            let (mut old, others): (Vec<_>, Vec<_>) =
                main.texts.drain(..).partition(|text| text.is_one_of(ACTOR));
            main.texts = others;
            for value in values {
                let place = old.iter().position(|actor| actor.text.trim() == value);
                let actor = place.map(|place| old.remove(place));
                let actor = actor.unwrap_or_else(|| Simple::new(ACTOR[0], value));
                main.texts.push(actor);
            }
            return;
        }
        main.remove(PERFORMER);
        main.set(ARTIST, &values.join(BETWEEN));
        if has_performer {
            main.set(ALBUM_ARTIST, &album_artists);
        }
    }

    /// The number and count of the disc, which other programs keep in the tag of a part.
    fn disc(&self) -> (u32, u32) {
        let main = self.main();
        if let Some(disc) = self.first(main, DISC) {
            return pair_of(&disc);
        }
        let part = self.first(self.at_level(PART), NUMBER);
        let count = part.as_ref().and_then(|_| self.first(main, TOTAL));
        (
            part.map_or(0, |part| leading_number(&part)),
            count.map_or(0, |count| leading_number(&count)),
        )
    }

    fn track(&self) -> (u32, u32) {
        let main = self.main();
        let track = self.first(main, NUMBER);
        let (number, count) = track.map_or((0, 0), |track| pair_of(&track));
        if count > 0 {
            return (number, count);
        }
        let is_of_discs = self.first(self.at_level(PART), NUMBER).is_some();
        let count = if self.is_song() {
            self.first(self.album(), TOTAL)
        } else {
            let volume = self.first(self.at_level(VOLUME), TOTAL);
            volume.or_else(|| self.first(main, TOTAL).filter(|_| !is_of_discs))
        };
        (number, count.map_or(0, |count| leading_number(&count)))
    }

    fn set_track(&mut self, number: u32, count: u32) {
        if self.is_song() {
            let album = self.album();
            self.level_mut(album, ALBUM).set(TOTAL, &shown(count));
            self.main_mut().set(NUMBER, &shown(number));
            return;
        }
        let is_of_discs = self.first(self.at_level(PART), NUMBER).is_some();
        self.remove(VOLUME, TOTAL);
        let main = self.main_mut();
        if !is_of_discs {
            main.remove(TOTAL);
        }
        main.set(NUMBER, &pair_text(number, count).unwrap_or_default());
    }

    fn set_disc(&mut self, number: u32, count: u32) {
        if self.first(self.at_level(PART), NUMBER).is_some() {
            self.remove(PART, NUMBER);
            self.main_mut().remove(TOTAL);
        }
        let disc = pair_text(number, count).unwrap_or_default();
        self.main_mut().set(DISC, &disc);
    }

    /// Where a text is, or else should be: in the song's own tag before the album's.
    fn place_of(&self, names: &[&str]) -> Option<usize> {
        let mut places = [self.main(), self.album()].into_iter().flatten();
        places.find(|place| self.tags[*place].has(names))
    }

    fn info_title(&self) -> Option<String> {
        let info = self.info.as_ref()?;
        child(info, INFO_TITLE).map(string)
    }
}

/// Nothing for 0.
fn shown(number: u32) -> String {
    pair_text(number, 0).unwrap_or_default()
}

/// The type and the bytes of an attached picture.
fn picture_of(attached: &[u8]) -> Option<Picture> {
    let parts = children(attached).ok()?;
    let mime = string(child(&parts, FILE_TYPE)?);
    if !mime.starts_with("image/") {
        return None;
    }
    let name = string(child(&parts, FILE_NAME).unwrap_or_default());
    // The names that covers have by agreement. A smaller one is only for lists.
    let kind = if name.to_ascii_lowercase().starts_with("cover") {
        PictureType::CoverFront
    } else {
        PictureType::Other
    };
    let data = child(&parts, FILE_DATA)?.to_vec();
    let picture = Picture::unchecked(data)
        .mime_type(MimeType::from_str(&mime))
        .pic_type(kind);
    Some(picture.build())
}

fn attached_of(picture: &Picture, place: usize) -> Vec<u8> {
    let mime = picture.mime_type().map_or("image/png", MimeType::as_str);
    let kind = mime.rsplit('/').next().unwrap_or("png");
    let ending = if kind == "jpeg" { "jpg" } else { kind };
    let name = match (place, picture.pic_type()) {
        (0, _) | (_, PictureType::CoverFront) => "cover".to_owned(),
        _ => format!("picture{place}"),
    };
    // It has to differ from the others in the file, and must not be 0.
    let number = picture.data().iter().fold(place as u64 + 1, |hash, byte| {
        (hash ^ u64::from(*byte)).wrapping_mul(0x0100_0000_01B3)
    });
    let description = picture.description().unwrap_or_default();
    let parts = [
        (FILE_DESCRIPTION, description.as_bytes().to_vec()),
        (FILE_NAME, format!("{name}.{ending}").into_bytes()),
        (FILE_TYPE, mime.as_bytes().to_vec()),
        (FILE_DATA, picture.data().to_vec()),
        (FILE_NUMBER, (number | 1).to_be_bytes().to_vec()),
    ];
    let parts: Vec<_> = parts
        .into_iter()
        .filter(|(_, data)| !data.is_empty())
        .collect();
    elements(&parts)
}

impl Fields for Matroska {
    fn text(&self, field: Text) -> Vec<String> {
        let main = self.main();
        let values = match field {
            Text::Title => {
                let title = self.first(main, TITLE).or_else(|| self.info_title());
                title.into_iter().collect()
            }
            Text::Performers => self.get(main, &["ACTOR", "PERFORMER", "ARTIST"]),
            Text::AlbumArtists => self.album_artists(),
            Text::Album => {
                let own = self.get(main, ALBUM_TITLE);
                if own.is_empty() {
                    self.get(self.album(), TITLE)
                } else {
                    own
                }
            }
            // A series is a level of its own to some programs.
            Text::Show if self.place_of(names(field)).is_none() => {
                self.get(self.at_level(COLLECTION), TITLE)
            }
            _ => self.get(self.place_of(names(field)), names(field)),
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
            Text::Title => {
                // Only in one place, as players show both. That of the file is what most programs
                // know, but a song can have a tag of its own.
                let is_song = self.is_song();
                let (mut tag, mut own) = (text.as_str(), "");
                if let Some(info) = self.info.as_mut() {
                    if !is_song {
                        (tag, own) = ("", text.as_str());
                    }
                    self.is_info_changed = true;
                    info.retain(|(id, _)| *id != INFO_TITLE);
                    if !own.is_empty() {
                        info.push((INFO_TITLE, own.as_bytes().to_vec()));
                    }
                }
                self.main_mut().set(TITLE, tag);
            }
            Text::Performers => self.set_performers(values),
            Text::AlbumArtists => self.set_album_artists(&text),
            Text::Album => {
                let has_own = !self.get(self.main(), ALBUM_TITLE).is_empty();
                if self.is_song() && !has_own {
                    let album = self.album();
                    self.level_mut(album, ALBUM).set(TITLE, &text);
                } else {
                    self.main_mut().set(ALBUM_TITLE, &text);
                }
            }
            Text::Show => {
                self.remove(COLLECTION, TITLE);
                self.set_plain(names(field), &text);
            }
            _ => self.set_plain(names(field), &text),
        }
    }

    fn number(&self, field: Number) -> u32 {
        let of = |names| self.first(self.place_of(names), names);
        match field {
            Number::Year => of(YEAR).map_or(0, |year| leading_number(&year)),
            Number::Tempo => of(TEMPO).map_or(0, |tempo| leading_number(&tempo)),
            Number::Season => of(SEASON).map_or(0, |season| leading_number(&season)),
            Number::Episode => of(EPISODE).map_or(0, |episode| leading_number(&episode)),
            Number::Track => self.track().0,
            Number::TrackCount => self.track().1,
            Number::Disc => self.disc().0,
            Number::DiscCount => self.disc().1,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let (track, disc) = (self.track(), self.disc());
        match field {
            Number::Year => self.set_plain(YEAR, &shown(value)),
            Number::Tempo => self.set_plain(TEMPO, &shown(value)),
            Number::Season => self.set_plain(SEASON, &shown(value)),
            Number::Episode => self.set_plain(EPISODE, &shown(value)),
            Number::Track => self.set_track(value, track.1),
            Number::TrackCount => self.set_track(track.0, value),
            Number::Disc => self.set_disc(value, disc.1),
            Number::DiscCount => self.set_disc(disc.0, value),
        }
    }

    fn rating(&self) -> Option<f64> {
        let rating = self.first(self.main(), RATING);
        rating.and_then(|rating| stars_of(&rating))
    }

    fn set_rating(&mut self, stars: u8) {
        self.main_mut().set(RATING, &shown(stars.into()));
    }

    fn pictures(&self) -> Vec<Picture> {
        let attached = self.attached.iter();
        attached.filter_map(|(_, data)| picture_of(data)).collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.are_pictures_changed = true;
        // Fonts and other files stay.
        self.attached.retain(|(_, data)| picture_of(data).is_none());
        let new = pictures.iter().enumerate();
        let new = new.map(|(place, picture)| (ATTACHED, attached_of(picture, place)));
        self.attached.extend(new);
    }

    fn save(&self, file: &mut File, _: WriteOptions) -> std::result::Result<(), FileEncodingError> {
        let mut parts = Vec::new();
        if self.is_info_changed {
            let info = self.info.iter().flatten();
            let info = info.filter(|(id, _)| !matches!(*id, VOID | CHECKSUM));
            parts.push((
                INFO,
                info.flat_map(|(id, data)| element(*id, data)).collect(),
            ));
        }
        if self.are_tags_changed {
            let tags = self.tags.iter().filter(|tag| !tag.texts.is_empty());
            parts.push((
                TAGS,
                tags.flat_map(|tag| element(TAG, &tag.data())).collect(),
            ));
        }
        if self.are_pictures_changed {
            parts.push((ATTACHMENTS, elements(&self.attached)));
        }
        Ok(Segment::find(file)?.replace(file, &parts)?)
    }
}

impl Matroska {
    /// Sets a text that is on its own.
    fn set_plain(&mut self, names: &[&str], text: &str) {
        let places = [self.main(), self.album()];
        if text.is_empty() {
            for place in places.into_iter().flatten() {
                self.level_mut(Some(place), ALBUM).remove(names);
            }
        } else {
            let place = self.place_of(names).or(self.main());
            self.level_mut(place, ALBUM).set(names, text);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{full, survives_damage, Folder};
    use super::super::{read, write, Edit};
    use super::*;

    const PICTURES: &[u8] = b"pictures and sound";

    /// A file with this much space after the list of its parts. No size for the pictures is one
    /// that was never filled in.
    fn film(tags: &[u8], space: u64, is_sized: bool) -> Vec<u8> {
        let size = [
            element(PIXEL_WIDTH, &[2, 128]),
            element(PIXEL_HEIGHT, &[1, 104]),
        ];
        let track = element(TRACK, &element(VIDEO, &size.concat()));
        let info = [
            element(INFO_SCALE, &[0x0F, 0x42, 0x40]),
            element(INFO_DURATION, &2500_f64.to_bits().to_be_bytes()),
        ];
        let info = element(INFO, &info.concat());
        let tracks = element(TRACKS, &track);
        let mut pictures = element(CLUSTER, PICTURES);
        if !is_sized {
            pictures[4] = 0xFF;
        }
        let seek = |id, place: u8| {
            let parts = [
                element(SEEK_ID, &id_bytes(id)),
                element(SEEK_POSITION, &[place]),
            ];
            element(SEEK, &parts.concat())
        };
        let length = info.len() as u8;
        let head = |at: u8| {
            let seeks = [seek(INFO, at), seek(TRACKS, at + length)];
            element(SEEK_HEAD, &seeks.concat())
        };
        let at = head(0).len() as u8 + space as u8;
        let space = if space > 0 { void(space) } else { Vec::new() };
        let all = [head(at), space, info, tracks, pictures, tags.to_vec()].concat();
        let mut file = element(0x1A45_DFA3, b"");
        file.extend(id_bytes(SEGMENT));
        file.extend(sized(all.len() as u64, 4).expect("size"));
        file.extend(all);
        file
    }

    fn tag(level: u8, texts: &[(&str, &str)]) -> Vec<u8> {
        let targets = element(TARGETS, &element(TARGET_LEVEL, &[level]));
        let texts = texts
            .iter()
            .map(|(name, text)| Simple::new(name, text).data);
        let texts = texts.flat_map(|data| element(SIMPLE, &data));
        element(TAG, &targets.into_iter().chain(texts).collect::<Vec<_>>())
    }

    /// Whether every part is where the list says.
    fn is_sound(path: &std::path::Path) -> bool {
        let mut file = File::open(path).expect("opens");
        let segment = Segment::find(&mut file).expect("found");
        let seeks = segment.seeks(&mut file).expect("list");
        let is_there = |(id, place): &(u32, u64)| {
            let header = header_at(&mut File::open(path).expect("opens"), *place);
            matches!(header, Ok(Some((found, _, _))) if found == *id)
        };
        seeks.len() >= 2 && seeks.iter().all(is_there)
    }

    #[test]
    fn space_has_the_length_it_should() {
        for length in [2, 3, 127, 128, 129, 130, 5000] {
            let space = void(length);
            assert_eq!(space.len() as u64, length);
            let (id, size, start) = header(&space).expect("header");
            assert_eq!((id, size), (VOID, Some(length - start as u64)));
        }
    }

    #[test]
    fn a_film_is_edited_with_its_pictures_in_place() {
        let folder = Folder::new("mkv");
        // With room in the list, and with so little that it needs another one.
        for (space, is_sized) in [(60, true), (0, true), (60, false)] {
            let film = film(&[], space, is_sized);
            let pictures = |data: &[u8]| data.windows(PICTURES.len()).position(|d| d == PICTURES);
            let path = folder.file("film.mkv", &film);
            write(&path, &full()).expect("written");
            let details = read(&path).expect("read");
            assert_eq!(details.title, "Title");
            assert_eq!(details.artist, "One; Two; Three");
            assert_eq!(details.album_artist, "Various");
            assert_eq!((details.track, details.track_count), (3, 12));
            assert_eq!((details.disc, details.disc_count), (1, 2));
            assert_eq!((details.year, details.beats_per_minute), (1997, 120));
            assert_eq!(details.rating, Some(4.0));
            assert_eq!(details.artwork, full().artwork);
            assert_eq!((details.width, details.height), (640, 360));
            assert_eq!(details.duration_ms, 2500);
            assert!(is_sound(&path));
            let data = std::fs::read(&path).expect("file");
            assert_eq!(pictures(&data), pictures(&film));
            // What was added at the end does not add up.
            let comment = Some("x".repeat(5000));
            let longer = Edit {
                comment,
                ..Edit::default()
            };
            for _ in 0..3 {
                write(&path, &longer).expect("written");
                write(&path, &full()).expect("written");
            }
            assert!(is_sound(&path));
            assert!(std::fs::metadata(&path).expect("file").len() < data.len() as u64 + 6000);
        }
    }

    #[test]
    fn songs_keep_the_tag_of_their_album() {
        let folder = Folder::new("mka");
        let song = tag(
            30,
            &[("TITLE", "Song"), ("ARTIST", "One"), ("PART_NUMBER", "3")],
        );
        let album = tag(
            50,
            &[("TITLE", "Album"), ("ARTIST", "Band"), ("TOTAL_PARTS", "9")],
        );
        let own = tag(50, &[("BPS", "123")]);
        let track = element(TARGETS, &element(TARGET_PARTS[0], &[7]));
        let track = [track, own[own.len() - 15..].to_vec()].concat();
        let tags = element(TAGS, &[song, album, element(TAG, &track)].concat());
        let mut data = film(&tags, 60, true);
        // Without a picture it is a song.
        let video = data
            .windows(3)
            .position(|d| d == [0xE0, 0x88, 0xB0])
            .expect("video");
        data[video] = 0xE1;
        let path = folder.file("song.mka", &data);
        let details = read(&path).expect("read");
        assert_eq!(
            (details.title.as_str(), details.artist.as_str()),
            ("Song", "One")
        );
        assert_eq!(
            (details.album.as_str(), details.album_artist.as_str()),
            ("Album", "Band")
        );
        assert_eq!((details.track, details.track_count), (3, 9));
        assert!(details.kbps > 0);
        let edit = Edit {
            title: Some("New".to_owned()),
            album: Some("Other".to_owned()),
            track_count: Some("10".to_owned()),
            ..Edit::default()
        };
        write(&path, &edit).expect("written");
        let details = read(&path).expect("read");
        assert_eq!(
            (details.title.as_str(), details.album.as_str()),
            ("New", "Other")
        );
        assert_eq!((details.track, details.track_count), (3, 10));
        let (file, _) = super::read(&mut File::open(&path).expect("opens")).expect("read");
        assert_eq!(file.tags.len(), 3);
        assert!(!file.tags[2].is_whole, "that of the track stays");
        assert_eq!(file.tags[2].get(&["BPS"]), ["123"]);
    }

    #[test]
    fn what_other_programs_wrote_is_read() {
        let folder = Folder::new("others");
        // As TagLib writes a song, with the artist for that of the album.
        let texts = [
            ("PERFORMER", "One"),
            ("PERFORMER", "Two"),
            ("ARTIST", "Band"),
            ("PART_NUMBER", "03"),
            ("TOTAL_PARTS", "2"),
        ];
        let tags = [
            tag(60, &[("TOTAL_PARTS", "12")]),
            tag(50, &texts),
            tag(40, &[("PART_NUMBER", "1")]),
        ];
        let path = folder.file("a.mkv", &film(&element(TAGS, &tags.concat()), 60, true));
        let numbers = |d: &super::super::Details| (d.track, d.track_count, d.disc, d.disc_count);
        let details = read(&path).expect("read");
        assert_eq!(details.artist, "One; Two");
        assert_eq!(details.album_artist, "Band");
        assert_eq!(numbers(&details), (3, 12, 1, 2));
        let edit = Edit {
            artist: Some("Three".to_owned()),
            disc: Some("2".to_owned()),
            ..Edit::default()
        };
        write(&path, &edit).expect("written");
        let details = read(&path).expect("read");
        assert_eq!(
            (details.artist.as_str(), details.album_artist.as_str()),
            ("Three", "Band")
        );
        assert_eq!(numbers(&details), (3, 12, 2, 2));
    }

    #[test]
    fn actors_keep_their_roles() {
        let folder = Folder::new("actors");
        let role = element(SIMPLE, &Simple::new("CHARACTER", "Hero").data);
        let actor = [Simple::new("ACTOR", "Ann").data, role].concat();
        let actor = [element(TARGETS, &[]), element(SIMPLE, &actor)].concat();
        let tags = element(TAGS, &element(TAG, &actor));
        let path = folder.file("a.mkv", &film(&tags, 60, true));
        let artist = Some("Bob; Ann".to_owned());
        write(
            &path,
            &Edit {
                artist,
                ..Edit::default()
            },
        )
        .expect("written");
        assert_eq!(read(&path).expect("read").artist, "Bob; Ann");
        let data = std::fs::read(&path).expect("file");
        assert!(data.windows(4).any(|d| d == b"Hero"));
    }

    #[test]
    fn damage_is_an_error() {
        let tags = element(TAGS, &tag(50, &[("TITLE", "Title"), ("ARTIST", "One")]));
        survives_damage("a.mkv", &film(&tags, 20, true));
    }
}
