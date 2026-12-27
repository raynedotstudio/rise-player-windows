//! Matroska keeps a line of subtitles among the pictures of its time, so the file is written anew
//! with those that are added, and without those that are not wanted.

use std::collections::HashMap;
use std::fs::File;
use std::io::{copy, BufWriter, Read, Result, Seek, SeekFrom, Write};
use std::ops::Range;
use std::path::Path;

use sha2::{Digest, Sha256};

use super::super::matroska::{
    child, children, element, elements, header_at, id_bytes, sized, string, unsigned, void,
    Element, CHECKSUM, CLUSTER, INFO, INFO_SCALE, SEEK, SEEK_HEAD, SEEK_ID, SEEK_POSITION, SEGMENT,
    TAG, TAGS, TARGETS, TRACK, TRACKS, VOID,
};
use super::super::room::{bytes_at, damaged, length_of};
use super::{long_codes, short_code, Added, Embedded, Track};

const EBML: u32 = 0x1A45_DFA3;
const DOCUMENT: u32 = 0x4282;
const CUES: u32 = 0x1C53_BB6B;
const CHAPTERS: u32 = 0x1043_A770;
const ATTACHMENTS: u32 = 0x1941_A469;

const TRACK_NUMBER: u32 = 0xD7;
const TRACK_UID: u32 = 0x73C5;
const TRACK_TYPE: u32 = 0x83;
const TRACK_NAME: u32 = 0x536E;
const TRACK_LANGUAGE: u32 = 0x22_B59C;
/// The newer one, which goes first.
const TRACK_LANGUAGE_TAG: u32 = 0x22_B59D;
const TRACK_CODEC: u32 = 0x86;
const TRACK_CODEC_HEAD: u32 = 0x63A2;
const TRACK_FORCED: u32 = 0x55AA;
const TRACK_FOR_DEAF: u32 = 0x55AB;
const TRACK_DEFAULT: u32 = 0x88;
const TRACK_LACING: u32 = 0x9C;
const TARGET_TRACK: u32 = 0x63C5;
const SUBTITLES: u64 = 0x11;

const TIME: u32 = 0xE7;
const POSITION: u32 = 0xA7;
const PREVIOUS_SIZE: u32 = 0xAB;
const SIMPLE_BLOCK: u32 = 0xA3;
const GROUP: u32 = 0xA0;
const BLOCK: u32 = 0xA1;
const BLOCK_DURATION: u32 = 0x9B;

const CUE: u32 = 0xBB;
const CUE_TIME: u32 = 0xB3;
const CUE_PLACE: u32 = 0xB7;
const CUE_TRACK: u32 = 0xF7;
const CUE_CLUSTER: u32 = 0xF1;
const CUE_DURATION: u32 = 0xB2;

/// Where the list of parts goes. It has at most seven, of about 20 bytes.
const HEAD: u64 = 256;

struct Part {
    id: u32,
    whole: Range<u64>,
    data: u64,
}

/// A group of pictures and sound from about the same time.
struct Cluster {
    part: Part,
    time: u64,
}

struct Film {
    /// Up to the segment.
    start: Range<u64>,
    is_webm: bool,
    data: u64,
    parts: Vec<Part>,
    /// Nanoseconds of what times are counted in.
    scale: u64,
}

/// The parts of some of the file. One without a size, as a recording that was cut off has them,
/// goes on to the next that cannot be in it.
fn walk(file: &mut File, within: Range<u64>, is_outer: fn(u32) -> bool) -> Result<Vec<Part>> {
    let mut all = Vec::new();
    let mut at = within.start;
    while at < within.end {
        let Some((id, size, width)) = header_at(file, at)? else {
            break;
        };
        let data = at + width as u64;
        let end = match size {
            Some(size) => data.saturating_add(size),
            None => {
                let mut end = data;
                while end < within.end {
                    match header_at(file, end)? {
                        Some((id, Some(size), width)) if !is_outer(id) => {
                            end = end.saturating_add(width as u64).saturating_add(size);
                        }
                        _ => break,
                    }
                }
                end
            }
        };
        // The last part of a film that was cut off is kept as far as it goes only when copying it
        // would not hide that, which cannot be told.
        if end > within.end {
            return Err(damaged("the file ends too early"));
        }
        all.push(Part {
            id,
            whole: at..end,
            data,
        });
        at = end;
    }
    Ok(all)
}

fn is_outer(id: u32) -> bool {
    [
        CLUSTER,
        CUES,
        TAGS,
        TRACKS,
        INFO,
        SEEK_HEAD,
        CHAPTERS,
        ATTACHMENTS,
    ]
    .contains(&id)
}

impl Film {
    fn read(file: &mut File) -> Result<Self> {
        let length = length_of(file)?;
        let (id, size, width) = header_at(file, 0)?.ok_or_else(|| damaged("it is empty"))?;
        let end = width as u64 + size.unwrap_or(0);
        if id != EBML || end > length {
            return Err(damaged("it does not start as it should"));
        }
        let about = children(&bytes_at(file, width as u64..end)?)?;
        let mut at = end;
        let (data, end) = loop {
            let missing = || damaged("there is no segment");
            let (id, size, width) = header_at(file, at)?.ok_or_else(missing)?;
            let data = at + width as u64;
            if id == SEGMENT {
                break (data, size.map_or(length, |size| data.saturating_add(size)));
            }
            at = data.saturating_add(size.ok_or_else(missing)?);
        };
        let mut film = Self {
            start: 0..at,
            is_webm: child(&about, DOCUMENT).is_some_and(|kind| string(kind) == "webm"),
            data,
            parts: walk(file, data..end, is_outer)?,
            scale: 1_000_000,
        };
        if let Some(info) = film.first(file, INFO)? {
            let scale = child(&children(&info)?, INFO_SCALE).map(unsigned);
            film.scale = scale.filter(|scale| *scale > 0).unwrap_or(film.scale);
        }
        Ok(film)
    }

    fn first(&self, file: &mut File, id: u32) -> Result<Option<Vec<u8>>> {
        let part = self.parts.iter().find(|part| part.id == id);
        part.map(|part| bytes_at(file, part.data..part.whole.end))
            .transpose()
    }

    fn tracks(&self, file: &mut File) -> Result<Vec<Element>> {
        let tracks = self.first(file, TRACKS)?;
        children(&tracks.ok_or_else(|| damaged("there are no tracks"))?)
    }

    fn ticks(&self, milliseconds: u64) -> u64 {
        let ticks = u128::from(milliseconds) * 1_000_000 / u128::from(self.scale);
        u64::try_from(ticks).unwrap_or(u64::MAX)
    }
}

fn format_of(codec: &str) -> &str {
    match codec {
        "S_TEXT/UTF8" => "SubRip",
        "S_TEXT/ASS" | "S_TEXT/SSA" | "S_ASS" | "S_SSA" => "SubStation Alpha",
        "S_TEXT/WEBVTT" | "D_WEBVTT/SUBTITLES" | "D_WEBVTT/CAPTIONS" => "WebVTT",
        "S_HDMV/PGS" => "Blu-ray (PGS)",
        "S_HDMV/TEXTST" => "Blu-ray text",
        "S_VOBSUB" => "DVD (VobSub)",
        "S_DVBSUB" => "DVB",
        other => other,
    }
}

pub(super) fn list(file: &mut File) -> Result<Embedded> {
    let film = Film::read(file)?;
    let mut tracks = Vec::new();
    for (_, track) in film.tracks(file)?.iter().filter(|(id, _)| *id == TRACK) {
        let track = children(track)?;
        let text = |id| child(&track, id).map(string);
        if child(&track, TRACK_TYPE).map(unsigned) != Some(SUBTITLES) {
            continue;
        }
        let language = text(TRACK_LANGUAGE_TAG).or(text(TRACK_LANGUAGE));
        tracks.push(Track {
            id: child(&track, TRACK_NUMBER).map_or(0, unsigned),
            // What is not said is English.
            language: short_code(language.as_deref().unwrap_or("eng")),
            title: text(TRACK_NAME).unwrap_or_default(),
            format: format_of(&text(TRACK_CODEC).unwrap_or_default()).to_owned(),
            is_forced: child(&track, TRACK_FORCED).is_some_and(|data| unsigned(data) != 0),
            is_for_deaf: child(&track, TRACK_FOR_DEAF).is_some_and(|data| unsigned(data) != 0),
        });
    }
    Ok(Embedded {
        can_edit: true,
        tracks,
    })
}

fn number(value: u64) -> Vec<u8> {
    let bytes = value.to_be_bytes();
    let zeros = bytes.iter().take_while(|b| **b == 0).count();
    bytes[zeros.min(7)..].to_vec()
}

/// A line of the subtitles that are added.
struct Line {
    track: u64,
    start: u64,
    length: u64,
    data: Vec<u8>,
}

impl Line {
    /// As it goes in a cluster, at a time from that of the cluster.
    fn group(&self, from_cluster: i16) -> Vec<u8> {
        let width = if self.track < 127 { 1 } else { 2 };
        let mut block = sized(self.track, width).unwrap_or_default();
        block.extend(from_cluster.to_be_bytes());
        // No flags.
        block.push(0);
        block.extend(&self.data);
        let parts = [
            element(BLOCK, &block),
            element(BLOCK_DURATION, &number(self.length)),
        ];
        element(GROUP, &parts.concat())
    }
}

/// The track for some subtitles, and their lines.
fn track_of(film: &Film, number_of: u64, added: &Added) -> (Vec<u8>, Vec<Line>) {
    let about = &added.about;
    let line = |start, end, data| Line {
        track: number_of,
        start: film.ticks(start),
        length: (film.ticks(end) - film.ticks(start)).max(1),
        data,
    };
    let (codec, head, lines): (_, _, Vec<Line>) = match &added.sheet.styled {
        Some(styled) if !film.is_webm => {
            let lines = styled.lines.iter().enumerate();
            let lines = lines.map(|(at, (start, end, text))| {
                line(*start, *end, format!("{at},{text}").into_bytes())
            });
            let codec = if styled.is_old {
                "S_TEXT/SSA"
            } else {
                "S_TEXT/ASS"
            };
            (codec, Some(styled.head.as_bytes()), lines.collect())
        }
        _ => {
            // Before the text go a name and a place, which are both blank.
            let before = if film.is_webm { "\n\n" } else { "" };
            let lines = added.sheet.lines.iter();
            let lines =
                lines.map(|l| line(l.start, l.end, format!("{before}{}", l.text).into_bytes()));
            let codec = if film.is_webm {
                "D_WEBVTT/SUBTITLES"
            } else {
                "S_TEXT/UTF8"
            };
            (codec, None, lines.collect())
        }
    };
    let mut hash = Sha256::new();
    hash.update(number_of.to_be_bytes());
    for line in &lines {
        hash.update(&line.data);
    }
    let mut parts = vec![
        element(TRACK_NUMBER, &number(number_of)),
        // Any number but 0 that no other has.
        element(TRACK_UID, &[&[1], &hash.finalize()[..7]].concat()),
        element(TRACK_TYPE, &number(SUBTITLES)),
        element(TRACK_DEFAULT, &[0]),
        element(TRACK_FORCED, &[about.is_forced.into()]),
        element(TRACK_LACING, &[0]),
        element(TRACK_CODEC, codec.as_bytes()),
        element(TRACK_LANGUAGE, long_codes(&about.language).0.as_bytes()),
    ];
    if !about.language.is_empty() {
        parts.push(element(TRACK_LANGUAGE_TAG, about.language.as_bytes()));
    }
    if !about.title.is_empty() {
        parts.push(element(TRACK_NAME, about.title.as_bytes()));
    }
    if let Some(head) = head {
        parts.push(element(TRACK_CODEC_HEAD, head));
    }
    (element(TRACK, &parts.concat()), lines)
}

/// The tags without those about tracks that are gone.
fn without(tags: &[u8], gone: &[u64]) -> Result<Vec<u8>> {
    let mut kept = Vec::new();
    for (id, data) in children(tags)? {
        let is_gone = id == TAG
            && children(child(&children(&data)?, TARGETS).unwrap_or_default())?
                .iter()
                .any(|(id, track)| *id == TARGET_TRACK && gone.contains(&unsigned(track)));
        if !is_gone && id != CHECKSUM {
            kept.push((id, data));
        }
    }
    Ok(elements(&kept))
}

struct Writer {
    out: BufWriter<File>,
    at: u64,
    /// Where the inside of the segment starts.
    data: u64,
    /// Where each part is, from there.
    seeks: Vec<(u32, u64)>,
}

impl Writer {
    fn add(&mut self, data: &[u8]) -> Result<()> {
        self.at += data.len() as u64;
        self.out.write_all(data)
    }

    fn copy(&mut self, file: &mut File, from: Range<u64>) -> Result<()> {
        let length = from.end - from.start;
        file.seek(SeekFrom::Start(from.start))?;
        if copy(&mut file.take(length), &mut self.out)? != length {
            return Err(damaged("the file ends too early"));
        }
        self.at += length;
        Ok(())
    }

    fn mark(&mut self, id: u32) -> u64 {
        let place = self.at - self.data;
        if self.seeks.iter().all(|(known, _)| *known != id) {
            self.seeks.push((id, place));
        }
        place
    }
}

/// Which track a block is of.
fn block_track(file: &mut File, part: &Part) -> Result<u64> {
    let inside = part.data..part.whole.end;
    let block = if part.id == GROUP {
        let inner = walk(file, inside, |_| false)?;
        let block = inner.iter().find(|part| part.id == BLOCK);
        let Some(block) = block else { return Ok(0) };
        block.data..block.whole.end
    } else {
        inside
    };
    let start = bytes_at(file, block.start..block.end.min(block.start + 8))?;
    Ok(super::super::matroska::number(&start, false).map_or(0, |(track, _)| track))
}

pub(super) fn edit(file: &mut File, aside: &Path, remove: &[u64], added: &[Added]) -> Result<()> {
    let film = Film::read(file)?;
    let mut tracks = film.tracks(file)?;
    let mut last = 0;
    let mut gone = Vec::new();
    let mut kept = Vec::new();
    for (id, data) in tracks.drain(..) {
        if id == TRACK {
            let track = children(&data)?;
            let of = child(&track, TRACK_NUMBER).map_or(0, unsigned);
            last = last.max(of);
            let is_subtitle = child(&track, TRACK_TYPE).map(unsigned) == Some(SUBTITLES);
            if is_subtitle && remove.contains(&of) {
                gone.push((of, child(&track, TRACK_UID).map_or(0, unsigned)));
                continue;
            }
        }
        if id != CHECKSUM && id != VOID {
            kept.push((id, data));
        }
    }
    let mut new_tracks = elements(&kept);
    let mut lines = Vec::new();
    for sheet in added {
        last += 1;
        let (track, more) = track_of(&film, last, sheet);
        new_tracks.extend(track);
        lines.extend(more);
    }
    if last >= 1 << 13 {
        return Err(damaged("it has too many tracks"));
    }
    lines.sort_by_key(|line| line.start);
    let gone_ids: Vec<u64> = gone.iter().map(|(of, _)| *of).collect();
    let gone_uids: Vec<u64> = gone.iter().map(|(_, uid)| *uid).collect();

    // When each cluster is, to know which lines go with it.
    let mut times = Vec::new();
    for part in film.parts.iter().filter(|part| part.id == CLUSTER) {
        let inner = first_time(file, part)?;
        times.push(inner);
    }
    if times.is_empty() {
        return Err(damaged("there are no pictures"));
    }
    let mut with: Vec<Vec<Line>> = times.iter().map(|_| Vec::new()).collect();
    for line in lines {
        let after = times.partition_point(|time| *time <= line.start);
        with[after.saturating_sub(1)].push(line);
    }

    let mut writer = Writer {
        out: BufWriter::with_capacity(1 << 20, File::create(aside)?),
        at: 0,
        data: 0,
        seeks: Vec::new(),
    };
    writer.copy(file, film.start.clone())?;
    writer.add(&id_bytes(SEGMENT))?;
    let size_at = writer.at;
    writer.add(&[0; 8])?;
    writer.data = writer.at;
    writer.add(&void(HEAD))?;
    let mut places = HashMap::new();
    let mut line_cues = Vec::new();
    let mut with = with.into_iter().zip(times);
    let mut is_tracked = false;
    for part in &film.parts {
        match part.id {
            // They are made anew, or no longer right.
            SEEK_HEAD | VOID | CHECKSUM | CUES => {}
            TRACKS if is_tracked => {}
            TRACKS => {
                is_tracked = true;
                writer.mark(TRACKS);
                writer.add(&element(TRACKS, &new_tracks))?;
            }
            TAGS if !gone.is_empty() => {
                let tags = without(&bytes_at(file, part.data..part.whole.end)?, &gone_uids)?;
                writer.mark(TAGS);
                writer.add(&element(TAGS, &tags))?;
            }
            CLUSTER => {
                let (lines, time) = with.next().unwrap_or_default();
                places.insert(part.whole.start - film.data, writer.at - writer.data);
                let cluster = Cluster {
                    part: Part {
                        id: part.id,
                        whole: part.whole.clone(),
                        data: part.data,
                    },
                    time,
                };
                write_cluster(
                    file,
                    &mut writer,
                    &cluster,
                    &lines,
                    &gone_ids,
                    &mut line_cues,
                )?;
            }
            _ => {
                writer.mark(part.id);
                writer.copy(file, part.whole.clone())?;
            }
        }
    }
    if let Some(cues) = film.first(file, CUES)? {
        let cues = new_cues(&cues, &places, &gone_ids, line_cues)?;
        writer.mark(CUES);
        writer.add(&element(CUES, &cues))?;
    }
    finish(writer, size_at)
}

fn first_time(file: &mut File, cluster: &Part) -> Result<u64> {
    let mut at = cluster.data;
    while at < cluster.whole.end {
        let (id, size, width) = header_at(file, at)?.ok_or_else(|| damaged("it has no time"))?;
        let data = at + width as u64;
        let end = data.saturating_add(size.ok_or_else(|| damaged("it has no time"))?);
        if id == TIME {
            return Ok(unsigned(&bytes_at(file, data..end.min(data + 8))?));
        }
        at = end;
    }
    Err(damaged("it has no time"))
}

/// A line that has a place in the index: its track, time, length and cluster.
type LineCue = (u64, u64, u64, u64);

fn write_cluster(
    file: &mut File,
    writer: &mut Writer,
    cluster: &Cluster,
    lines: &[Line],
    gone: &[u64],
    cues: &mut Vec<LineCue>,
) -> Result<()> {
    let part = &cluster.part;
    let mut kept: Vec<Range<u64>> = Vec::new();
    for inner in walk(file, part.data..part.whole.end, |_| false)? {
        let is_dropped = match inner.id {
            TIME | POSITION | PREVIOUS_SIZE | CHECKSUM | VOID => true,
            SIMPLE_BLOCK | GROUP if !gone.is_empty() => gone.contains(&block_track(file, &inner)?),
            _ => false,
        };
        match kept.last_mut() {
            _ if is_dropped => {}
            Some(last) if last.end == inner.whole.start => last.end = inner.whole.end,
            _ => kept.push(inner.whole),
        }
    }
    // The lines go first, so that they are read before the pictures they are for.
    let mut start = element(TIME, &number(cluster.time));
    let mut later = Vec::new();
    let place = writer.mark(CLUSTER);
    for line in lines {
        let from = i128::from(line.start) - i128::from(cluster.time);
        if let Ok(from) = i16::try_from(from) {
            start.extend(line.group(from));
            cues.push((line.track, line.start, line.length, place));
        } else {
            later.push(line);
        }
    }
    let length: u64 = kept.iter().map(|range| range.end - range.start).sum();
    writer.add(&id_bytes(CLUSTER))?;
    let size = sized(start.len() as u64 + length, 8);
    writer.add(&size.ok_or_else(|| damaged("it is too large"))?)?;
    writer.add(&start)?;
    for range in kept {
        writer.copy(file, range)?;
    }
    // A long time without pictures, or after the last. A place in a cluster only goes so far.
    for line in later {
        let place = writer.mark(CLUSTER);
        let inner = [element(TIME, &number(line.start)), line.group(0)].concat();
        writer.add(&element(CLUSTER, &inner))?;
        cues.push((line.track, line.start, line.length, place));
    }
    Ok(())
}

/// The index, with where everything is now.
fn new_cues(
    old: &[u8],
    places: &HashMap<u64, u64>,
    gone: &[u64],
    lines: Vec<LineCue>,
) -> Result<Vec<u8>> {
    let mut cues: Vec<(u64, Vec<u8>)> = Vec::new();
    for (_, cue) in children(old)?.iter().filter(|(id, _)| *id == CUE) {
        let cue = children(cue)?;
        let time = child(&cue, CUE_TIME).map_or(0, unsigned);
        let mut new = element(CUE_TIME, &number(time));
        let mut has_place = false;
        for (_, place) in cue.iter().filter(|(id, _)| *id == CUE_PLACE) {
            let place = children(place)?;
            let track = child(&place, CUE_TRACK).map_or(0, unsigned);
            let cluster = child(&place, CUE_CLUSTER).map_or(0, unsigned);
            let Some(cluster) = places.get(&cluster).filter(|_| !gone.contains(&track)) else {
                continue;
            };
            // Where in the cluster is no longer right, and does not have to be said.
            let mut parts = vec![(CUE_TRACK, number(track)), (CUE_CLUSTER, number(*cluster))];
            if let Some(length) = child(&place, CUE_DURATION) {
                parts.push((CUE_DURATION, length.to_vec()));
            }
            new.extend(element(CUE_PLACE, &elements(&parts)));
            has_place = true;
        }
        if has_place {
            cues.push((time, element(CUE, &new)));
        }
    }
    for (track, time, length, cluster) in lines {
        let place = elements(&[
            (CUE_TRACK, number(track)),
            (CUE_CLUSTER, number(cluster)),
            (CUE_DURATION, number(length)),
        ]);
        let cue = elements(&[(CUE_TIME, number(time)), (CUE_PLACE, place)]);
        cues.push((time, element(CUE, &cue)));
    }
    cues.sort_by_key(|(time, _)| *time);
    Ok(cues.into_iter().flat_map(|(_, cue)| cue).collect())
}

/// Fills in what was not known at the start.
fn finish(writer: Writer, size_at: u64) -> Result<()> {
    let known = [INFO, TRACKS, CUES, TAGS, CHAPTERS, ATTACHMENTS];
    let seeks = writer.seeks.iter().filter(|(id, _)| known.contains(id));
    let seeks = seeks.flat_map(|(id, place)| {
        let parts = [
            element(SEEK_ID, &id_bytes(*id)),
            element(SEEK_POSITION, &number(*place)),
        ];
        element(SEEK, &parts.concat())
    });
    let mut head = element(SEEK_HEAD, &seeks.collect::<Vec<_>>());
    let left = HEAD - head.len() as u64;
    head.extend(void(left));
    let size = sized(writer.at - writer.data, 8).ok_or_else(|| damaged("it is too large"))?;
    let mut file = writer
        .out
        .into_inner()
        .map_err(std::io::IntoInnerError::into_error)?;
    file.seek(SeekFrom::Start(size_at))?;
    file.write_all(&size)?;
    file.write_all(&head)?;
    file.sync_all()
}

#[cfg(test)]
mod tests {
    use super::super::super::tests::Folder;
    use super::super::{edit, list, New};
    use super::*;

    fn block(track: u8, from: u8, data: &[u8]) -> Vec<u8> {
        element(
            SIMPLE_BLOCK,
            &[&[0x80 | track, 0, from, 0x80], data].concat(),
        )
    }

    /// Two groups of pictures, 10 seconds apart, of which the second may have no size.
    fn film(is_sized: bool) -> Vec<u8> {
        let track = element(
            TRACK,
            &elements(&[
                (TRACK_NUMBER, vec![1]),
                (TRACK_UID, vec![9]),
                (TRACK_TYPE, vec![1]),
            ]),
        );
        let time = |time: u64| element(TIME, &number(time));
        let first = element(
            CLUSTER,
            &[time(0), block(1, 0, b"one"), block(1, 40, b"two")].concat(),
        );
        let mut second = id_bytes(CLUSTER);
        let inner = [
            time(10_000),
            element(PREVIOUS_SIZE, &[1]),
            block(1, 0, b"three"),
        ]
        .concat();
        second.extend(if is_sized {
            sized(inner.len() as u64, 1).expect("fits")
        } else {
            vec![0xFF]
        });
        second.extend(inner);
        let tracks = element(TRACKS, &track);
        let info = element(INFO, &element(INFO_SCALE, &number(1_000_000)));
        let at = (info.len() + tracks.len()) as u64;
        let cue = |time: u64, place: u64| {
            let place = elements(&[(CUE_TRACK, vec![1]), (CUE_CLUSTER, number(place))]);
            element(
                CUE,
                &elements(&[(CUE_TIME, number(time)), (CUE_PLACE, place)]),
            )
        };
        let cues = [cue(0, at), cue(10_000, at + first.len() as u64)].concat();
        let all = [info, tracks, first, second, element(CUES, &cues)].concat();
        [
            element(EBML, &element(DOCUMENT, b"matroska")),
            element(SEGMENT, &all),
        ]
        .concat()
    }

    /// Every block, as its track, time and data; and whether the index is right.
    fn blocks(path: &Path) -> Vec<(u64, u64, String)> {
        let mut file = File::open(path).expect("opens");
        let film = Film::read(&mut file).expect("read");
        let mut all = Vec::new();
        let mut places = Vec::new();
        for part in film.parts.iter().filter(|part| part.id == CLUSTER) {
            places.push(part.whole.start - film.data);
            let time = first_time(&mut file, part).expect("time");
            for inner in walk(&mut file, part.data..part.whole.end, |_| false).expect("inner") {
                let data = bytes_at(&mut file, inner.data..inner.whole.end).expect("data");
                let data = match inner.id {
                    SIMPLE_BLOCK => data,
                    GROUP => child(&children(&data).expect("group"), BLOCK)
                        .expect("block")
                        .to_vec(),
                    _ => continue,
                };
                let from = u64::from(u16::from_be_bytes([data[1], data[2]]));
                let words = String::from_utf8_lossy(&data[4..]).into_owned();
                all.push((u64::from(data[0] & 0x7F), time + from, words));
            }
        }
        let cues = film.first(&mut file, CUES).expect("cues").expect("cues");
        for (_, cue) in children(&cues).expect("cues") {
            let cue = children(&cue).expect("cue");
            let place = children(child(&cue, CUE_PLACE).expect("place")).expect("place");
            let place = unsigned(child(&place, CUE_CLUSTER).expect("cluster"));
            assert!(places.contains(&place), "{place} is not in {places:?}");
        }
        all
    }

    const LINES: &str = "1\n00:00:01,000 --> 00:00:02,000\nHello\n\n\
                         2\n00:00:11,000 --> 00:00:12,000\nthere\n\n\
                         3\n00:02:00,000 --> 00:02:01,000\nLate\n";

    #[test]
    fn subtitles_go_in_and_come_out() {
        let folder = Folder::new("subtitles_matroska");
        let sheet = folder.file("a.srt", LINES.as_bytes());
        for is_sized in [true, false] {
            let path = folder.file("a.mkv", &film(is_sized));
            let before = blocks(&path);
            let new = New {
                path: sheet.clone(),
                language: "fr".into(),
                title: "Mine".into(),
                is_forced: true,
            };
            edit(&path, &[], &[new.clone(), new]).expect("added");
            let found = list(&path).expect("listed").tracks;
            assert_eq!(found.len(), 2);
            assert_eq!((found[0].id, found[0].language.as_str()), (2, "fr"));
            assert_eq!(
                (found[0].title.as_str(), found[0].is_forced),
                ("Mine", true)
            );
            assert_eq!(found[0].format, "SubRip");
            let all = blocks(&path);
            assert_eq!(all.len(), before.len() + 6);
            for line in [
                (2, 1000, "Hello"),
                (3, 11_000, "there"),
                (2, 120_000, "Late"),
            ] {
                assert!(
                    all.contains(&(line.0, line.1, line.2.to_owned())),
                    "{all:?}"
                );
            }

            edit(&path, &[2, 3], &[]).expect("removed");
            assert!(list(&path).expect("listed").tracks.is_empty());
            assert_eq!(blocks(&path), before);
            // A picture is not a subtitle, whatever was asked.
            edit(&path, &[1], &[]).expect("nothing");
            assert_eq!(blocks(&path), before);
        }
    }

    #[test]
    fn a_damaged_film_is_left_alone() {
        let folder = Folder::new("subtitles_damage");
        let sheet = folder.file("a.srt", LINES.as_bytes());
        let whole = film(true);
        let new = New {
            path: sheet,
            ..New::default()
        };
        for length in 0..whole.len() {
            let path = folder.file("a.mkv", &whole[..length]);
            let _ = list(&path);
            if edit(&path, &[], std::slice::from_ref(&new)).is_err() {
                assert_eq!(std::fs::read(&path).expect("read"), &whole[..length]);
            }
            assert!(!folder.file("x", b"").with_file_name("a.mkv.part").exists());
        }
        for place in 0..whole.len() {
            for value in [0, 0x7F, 0xFF] {
                let mut data = whole.clone();
                data[place] = value;
                let path = folder.file("a.mkv", &data);
                let _ = edit(&path, &[2], std::slice::from_ref(&new));
                let _ = list(&path);
            }
        }
    }
}
