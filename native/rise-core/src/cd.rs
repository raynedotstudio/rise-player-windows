//! Audio CD table of contents, CD-TEXT and MusicBrainz disc IDs. Parses the raw buffers the
//! platform's drive layer reads; no device access here.

use serde::{Deserialize, Serialize};

const LEAD_IN_FRAMES: i32 = 150;
/// Gap MusicBrainz assumes between the audio session and a trailing data session (Enhanced CD).
const DATA_SESSION_GAP_FRAMES: i32 = 11_400;
const DESCRIPTOR_SIZE: usize = 8;
const LEAD_OUT_TRACK_NUMBER: u8 = 0xAA;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CdTocTrack {
    pub number: i32,
    pub start_lba: i32,
    pub sector_count: i32,
    pub is_audio: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CdToc {
    pub first_track: i32,
    pub last_track: i32,
    pub lead_out_lba: i32,
    pub tracks: Vec<CdTocTrack>,
}

/// Parses the buffer returned by `IOCTL_CDROM_READ_TOC`.
pub fn parse_cd_toc(data: &[u8]) -> Option<CdToc> {
    if data.len() < 4 + DESCRIPTOR_SIZE {
        return None;
    }

    let raw_len = (((data[0] as usize) << 8) | (data[1] as usize)) + 2;
    let total = data.len().min(raw_len.max(4));
    let first = i32::from(data[2]);
    let last = i32::from(data[3]);
    if first == 0 || first > 99 || last < first || last > 99 {
        return None;
    }

    let mut entries: Vec<(i32, i32, bool)> = Vec::new();
    let mut lead_out: i32 = -1;
    let mut offset = 4usize;

    while offset + DESCRIPTOR_SIZE <= total {
        let number_u8 = data[offset + 2];
        let control = data[offset + 1] & 0x0F;
        let lba = i32::from_be_bytes([
            data[offset + 4],
            data[offset + 5],
            data[offset + 6],
            data[offset + 7],
        ]);
        if number_u8 == LEAD_OUT_TRACK_NUMBER {
            lead_out = lba;
        } else {
            let number = i32::from(number_u8);
            if number >= first && number <= last {
                entries.push((number, lba, (control & 0x04) == 0));
            }
        }
        offset += DESCRIPTOR_SIZE;
    }

    if lead_out < 0 || entries.is_empty() {
        return None;
    }

    entries.sort_by_key(|e| e.0);
    let mut tracks = Vec::with_capacity(entries.len());
    for i in 0..entries.len() {
        let end = if i + 1 < entries.len() {
            entries[i + 1].1
        } else {
            lead_out
        };
        let sectors = (end - entries[i].1).max(0);
        tracks.push(CdTocTrack {
            number: entries[i].0,
            start_lba: entries[i].1,
            sector_count: sectors,
            is_audio: entries[i].2,
        });
    }

    Some(CdToc {
        first_track: first,
        last_track: last,
        lead_out_lba: lead_out,
        tracks,
    })
}

/// Turns a full table of contents (format 2 of `READ TOC`), which is what macOS keeps of a disc,
/// into the short one that [`parse_cd_toc`] reads.
pub fn short_toc(full: &[u8]) -> Option<Vec<u8>> {
    const ENTRY_BYTES: usize = 11;
    const LEAD_OUT_POINT: u8 = 0xA2;
    let length = usize::from(u16::from_be_bytes([*full.first()?, *full.get(1)?])) + 2;
    let entries = full.get(4..length.min(full.len()))?;
    let mut tracks = std::collections::BTreeMap::new();
    let mut lead_out = None;
    for entry in entries.chunks_exact(ENTRY_BYTES) {
        // Only this kind of entry has places in it.
        if entry[1] >> 4 != 1 {
            continue;
        }
        let [minute, second, frame] = [entry[8], entry[9], entry[10]].map(i32::from);
        // Times count from two seconds before the first sector.
        let sector = (minute * 60 + second) * 75 + frame - 150;
        match entry[3] {
            point @ 1..=99 => {
                tracks.insert(point, (entry[1], sector));
            }
            // The last session is where the disc ends.
            LEAD_OUT_POINT => lead_out = lead_out.max(Some((entry[0], entry[1], sector))),
            _ => {}
        }
    }
    let (first, last) = (*tracks.keys().next()?, *tracks.keys().next_back()?);
    let (_, control, end) = lead_out?;
    let mut short = vec![0, 0, first, last];
    let ends = std::iter::once((LEAD_OUT_TRACK_NUMBER, (control, end)));
    for (number, (control, sector)) in tracks.into_iter().chain(ends) {
        short.extend([0, control, number, 0]);
        short.extend(sector.to_be_bytes());
    }
    let length = u16::try_from(short.len() - 2).ok()?;
    short[..2].copy_from_slice(&length.to_be_bytes());
    Some(short)
}

/// The bytes of a raw sector.
pub const SECTOR_BYTES: usize = 2352;
/// The longest silence taken for the gap before a data track.
const LONGEST_GAP_SECTORS: i32 = 150;
/// How many sectors are read at once while looking for the end of the sound.
const GAP_STEP_SECTORS: i32 = 16;

/// Reads raw sectors: the first, how many, and where to. False when the drive cannot.
pub type ReadSectors<'a> = &'a mut dyn FnMut(i32, i32, &mut [u8]) -> bool;

/// Finds where the tracks are on a disc whose contents give no length for some of its sound. Some
/// virtual drives say that every track starts at 0, but have the kinds of track and the end of the
/// disc right. The sound is shared out evenly between its tracks.
pub fn repair_toc(toc: CdToc, read: ReadSectors<'_>) -> CdToc {
    let sound: Vec<&CdTocTrack> = toc.tracks.iter().filter(|track| track.is_audio).collect();
    let lead_out = toc.lead_out_lba;
    if lead_out <= 1 || sound.iter().all(|track| track.sector_count > 0) {
        return toc;
    }
    let count = sound.len() as i64;
    let starts = sound.iter().map(|track| track.start_lba);
    let start = starts.min().unwrap_or(0).max(0);

    let mut end = lead_out;
    let mut data = None;
    if toc.tracks.iter().any(|track| !track.is_audio) && is_data(lead_out - 1, read) {
        let first = first_data_sector(lead_out - 1, read);
        data = Some(first).filter(|first| *first > 0);
        if first > start {
            end = end_of_sound(first, start, read);
        }
    }
    if end <= start {
        return toc;
    }

    let share = |index: i64| start + (i64::from(end - start) * index / count) as i32;
    let mut index = 0;
    let tracks = toc.tracks.into_iter().map(|track| {
        let (from, to) = if track.is_audio {
            index += 1;
            (share(index - 1), share(index))
        } else if let Some(data) = data {
            (data, lead_out)
        } else {
            return track;
        };
        CdTocTrack {
            start_lba: from,
            sector_count: to - from,
            ..track
        }
    });
    CdToc {
        tracks: tracks.collect(),
        ..toc
    }
}

/// Whether a sector starts with the marks that only data has.
fn is_data(sector: i32, read: ReadSectors<'_>) -> bool {
    let mut bytes = [0; SECTOR_BYTES];
    read(sector, 1, &mut bytes)
        && bytes[0] == 0
        && bytes[1..11].iter().all(|byte| *byte == 0xFF)
        && bytes[11] == 0
}

/// Sound comes before data, so the first sector of data is found by halving.
fn first_data_sector(last: i32, read: ReadSectors<'_>) -> i32 {
    let (mut low, mut high) = (0, last);
    while low < high {
        let middle = low + (high - low) / 2;
        if is_data(middle, read) {
            high = middle;
        } else {
            low = middle + 1;
        }
    }
    low
}

/// Where the sound before `data` ends, leaving out a short silence.
fn end_of_sound(data: i32, start: i32, read: ReadSectors<'_>) -> i32 {
    let limit = start.max(data - LONGEST_GAP_SECTORS);
    let mut buffer = vec![0; GAP_STEP_SECTORS as usize * SECTOR_BYTES];
    let mut end = data;
    while end > limit {
        let from = limit.max(end - GAP_STEP_SECTORS);
        let bytes = &mut buffer[..(end - from) as usize * SECTOR_BYTES];
        if !read(from, end - from, bytes) {
            return end;
        }
        let mut sectors = bytes.chunks_exact(SECTOR_BYTES);
        if let Some(last) = sectors.rposition(|sector| sector.iter().any(|byte| *byte != 0)) {
            return from + last as i32 + 1;
        }
        end = from;
    }
    limit
}

/// Computes the MusicBrainz Disc ID from audio track offsets in the TOC.
/// https://musicbrainz.org/doc/Disc_ID_Calculation
pub fn compute_musicbrainz_disc_id(toc: &CdToc) -> String {
    let mut audio: Vec<&CdTocTrack> = toc.tracks.iter().filter(|t| t.is_audio).collect();
    audio.sort_by_key(|t| t.number);
    let Some(last_audio) = audio.last() else {
        return String::new();
    };
    // On an Enhanced CD the audio session ends before the trailing data track, not at the disc's
    // lead-out; MusicBrainz defines the audio lead-out as that track's start minus the gap.
    let lead_out = toc
        .tracks
        .iter()
        .filter(|t| !t.is_audio && t.number > last_audio.number)
        .map(|t| t.start_lba - DATA_SESSION_GAP_FRAMES)
        .min()
        .unwrap_or(toc.lead_out_lba);

    use std::fmt::Write;
    let mut input = String::with_capacity(804);
    let _ = write!(
        &mut input,
        "{:02X}{:02X}{:08X}",
        audio[0].number,
        last_audio.number,
        lead_out + LEAD_IN_FRAMES
    );

    let mut next_track = 0usize;
    for number in 1..=99 {
        let mut offset = 0i32;
        while next_track < audio.len() && audio[next_track].number < number {
            next_track += 1;
        }
        if next_track < audio.len() && audio[next_track].number == number {
            offset = audio[next_track].start_lba + LEAD_IN_FRAMES;
        }
        let _ = write!(&mut input, "{offset:08X}");
    }

    let hash = sha1_digest(input.as_bytes());
    musicbrainz_base64(&hash)
}

fn sha1_digest(data: &[u8]) -> [u8; 20] {
    let mut h0: u32 = 0x6745_2301;
    let mut h1: u32 = 0xEFCD_AB89;
    let mut h2: u32 = 0x98BA_DCFE;
    let mut h3: u32 = 0x1032_5476;
    let mut h4: u32 = 0xC3D2_E1F0;

    let bit_len = (data.len() as u64) * 8;
    let mut padded = Vec::with_capacity(data.len() + 72);
    padded.extend_from_slice(data);
    padded.push(0x80);
    while (padded.len() % 64) != 56 {
        padded.push(0);
    }
    padded.extend_from_slice(&bit_len.to_be_bytes());

    for chunk in padded.chunks_exact(64) {
        let mut w = [0u32; 80];
        for (i, word) in chunk.chunks_exact(4).enumerate() {
            w[i] = u32::from_be_bytes([word[0], word[1], word[2], word[3]]);
        }
        for i in 16..80 {
            w[i] = (w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16]).rotate_left(1);
        }

        let (mut a, mut b, mut c, mut d, mut e) = (h0, h1, h2, h3, h4);
        for (i, &wi) in w.iter().enumerate() {
            let (f, k) = match i {
                0..=19 => ((b & c) | ((!b) & d), 0x5A82_7999),
                20..=39 => (b ^ c ^ d, 0x6ED9_EBA1),
                40..=59 => ((b & c) | (b & d) | (c & d), 0x8F1B_BCDC),
                _ => (b ^ c ^ d, 0xCA62_C1D6),
            };
            let temp = a
                .rotate_left(5)
                .wrapping_add(f)
                .wrapping_add(e)
                .wrapping_add(k)
                .wrapping_add(wi);
            e = d;
            d = c;
            c = b.rotate_left(30);
            b = a;
            a = temp;
        }

        h0 = h0.wrapping_add(a);
        h1 = h1.wrapping_add(b);
        h2 = h2.wrapping_add(c);
        h3 = h3.wrapping_add(d);
        h4 = h4.wrapping_add(e);
    }

    let mut out = [0u8; 20];
    for (i, h) in [h0, h1, h2, h3, h4].into_iter().enumerate() {
        out[i * 4..i * 4 + 4].copy_from_slice(&h.to_be_bytes());
    }
    out
}

fn musicbrainz_base64(bytes: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._";
    let mut out = String::with_capacity(bytes.len().div_ceil(3) * 4);
    for chunk in bytes.chunks(3) {
        let b0 = u32::from(chunk[0]);
        let b1 = if chunk.len() > 1 {
            u32::from(chunk[1])
        } else {
            0
        };
        let b2 = if chunk.len() > 2 {
            u32::from(chunk[2])
        } else {
            0
        };
        let triple = (b0 << 16) | (b1 << 8) | b2;

        out.push(TABLE[((triple >> 18) & 0x3F) as usize] as char);
        out.push(TABLE[((triple >> 12) & 0x3F) as usize] as char);
        out.push(if chunk.len() > 1 {
            TABLE[((triple >> 6) & 0x3F) as usize] as char
        } else {
            '-'
        });
        out.push(if chunk.len() > 2 {
            TABLE[(triple & 0x3F) as usize] as char
        } else {
            '-'
        });
    }
    out
}

pub const CD_TEXT_TITLE_PACK: u8 = 0x80;
pub const CD_TEXT_PERFORMER_PACK: u8 = 0x81;
const CD_TEXT_PACK_SIZE: usize = 18;
const CD_TEXT_TEXT_SIZE: usize = 12;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CdTextTrack {
    pub track_number: i32,
    pub title: String,
    pub artist: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CdTextInfo {
    pub title: String,
    pub artist: String,
    pub tracks: Vec<CdTextTrack>,
}

struct RawPack {
    sequence: u8,
    wide: bool,
    text: [u8; CD_TEXT_TEXT_SIZE],
}

/// Decodes CD-TEXT packs (18 bytes each) as returned by `IOCTL_CDROM_READ_TOC_EX`.
pub fn parse_cd_text(packs: &[u8]) -> CdTextInfo {
    use std::collections::BTreeMap;

    let mut groups: BTreeMap<(u8, u8, u8), Vec<RawPack>> = BTreeMap::new();
    let mut offset = 0usize;
    while offset + CD_TEXT_PACK_SIZE <= packs.len() {
        let pack_type = packs[offset];
        if pack_type == CD_TEXT_TITLE_PACK || pack_type == CD_TEXT_PERFORMER_PACK {
            let track = packs[offset + 1] & 0x7F;
            if track <= 99 {
                let sequence = packs[offset + 2];
                let flags = packs[offset + 3];
                let block = (flags >> 4) & 0x07;
                let wide = (flags & 0x80) != 0;
                let mut text = [0u8; CD_TEXT_TEXT_SIZE];
                text.copy_from_slice(&packs[offset + 4..offset + 4 + CD_TEXT_TEXT_SIZE]);
                groups
                    .entry((block, pack_type, track))
                    .or_default()
                    .push(RawPack {
                        sequence,
                        wide,
                        text,
                    });
            }
        }
        offset += CD_TEXT_PACK_SIZE;
    }

    if groups.is_empty() {
        return CdTextInfo::default();
    }

    let mut decoded: BTreeMap<(u8, u8, u8), String> = BTreeMap::new();
    let mut blocks: Vec<u8> = Vec::new();
    for (key, mut list) in groups {
        if !blocks.contains(&key.0) {
            blocks.push(key.0);
        }
        list.sort_by_key(|p| p.sequence);
        decoded.insert(key, decode_cd_text_packs(&list));
    }

    let block_to_use = blocks
        .iter()
        .copied()
        .find(|&b| decoded.iter().any(|(k, v)| k.0 == b && !v.is_empty()))
        .unwrap_or(blocks[0]);

    let field = |pack_type: u8, track: u8| -> String {
        decoded
            .get(&(block_to_use, pack_type, track))
            .cloned()
            .unwrap_or_default()
    };

    let mut track_numbers: Vec<u8> = decoded
        .keys()
        .filter(|k| k.0 == block_to_use && k.2 > 0)
        .map(|k| k.2)
        .collect();
    track_numbers.sort_unstable();
    track_numbers.dedup();

    let mut tracks = Vec::new();
    for num in track_numbers {
        let title = field(CD_TEXT_TITLE_PACK, num);
        let artist = field(CD_TEXT_PERFORMER_PACK, num);
        if !title.is_empty() || !artist.is_empty() {
            tracks.push(CdTextTrack {
                track_number: i32::from(num),
                title,
                artist,
            });
        }
    }

    CdTextInfo {
        title: field(CD_TEXT_TITLE_PACK, 0),
        artist: field(CD_TEXT_PERFORMER_PACK, 0),
        tracks,
    }
}

fn decode_cd_text_packs(packs: &[RawPack]) -> String {
    let mut bytes = Vec::with_capacity(packs.len() * CD_TEXT_TEXT_SIZE);
    for p in packs {
        bytes.extend_from_slice(&p.text);
    }

    if packs[0].wide {
        let mut units = Vec::with_capacity(bytes.len() / 2);
        for pair in bytes.chunks_exact(2) {
            let ch = u16::from_be_bytes([pair[0], pair[1]]);
            if ch == 0 {
                break;
            }
            units.push(ch);
        }
        return String::from_utf16_lossy(&units).trim().to_owned();
    }

    let mut out = String::with_capacity(bytes.len());
    for &b in &bytes {
        if b == 0 {
            break;
        }
        out.push(b as char);
    }
    out.trim().to_owned()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn computes_musicbrainz_disc_id() {
        let toc = CdToc {
            first_track: 1,
            last_track: 2,
            lead_out_lba: 30000,
            tracks: vec![
                CdTocTrack {
                    number: 1,
                    start_lba: 0,
                    sector_count: 15000,
                    is_audio: true,
                },
                CdTocTrack {
                    number: 2,
                    start_lba: 15000,
                    sector_count: 15000,
                    is_audio: true,
                },
            ],
        };
        let id = compute_musicbrainz_disc_id(&toc);
        assert_eq!(id.len(), 28);
        assert!(id.ends_with('-'));
    }

    #[test]
    fn enhanced_cd_lead_out_is_the_data_track_start_minus_the_gap() {
        let audio_only = |lead_out_lba| CdToc {
            first_track: 1,
            last_track: 1,
            lead_out_lba,
            tracks: vec![CdTocTrack {
                number: 1,
                start_lba: 0,
                sector_count: 20_000,
                is_audio: true,
            }],
        };
        let mut enhanced = audio_only(90_000);
        enhanced.last_track = 2;
        enhanced.tracks.push(CdTocTrack {
            number: 2,
            start_lba: 31_400,
            sector_count: 58_600,
            is_audio: false,
        });

        assert_eq!(
            compute_musicbrainz_disc_id(&enhanced),
            compute_musicbrainz_disc_id(&audio_only(20_000))
        );
        assert_ne!(
            compute_musicbrainz_disc_id(&enhanced),
            compute_musicbrainz_disc_id(&audio_only(90_000))
        );
    }

    #[test]
    fn sha1_matches_standard_vectors() {
        let hex = |d: [u8; 20]| d.iter().map(|b| format!("{b:02x}")).collect::<String>();
        assert_eq!(
            hex(sha1_digest(b"")),
            "da39a3ee5e6b4b0d3255bfef95601890afd80709"
        );
        assert_eq!(
            hex(sha1_digest(b"abc")),
            "a9993e364706816aba3e25717850c26c9cd0d89d"
        );
        // 64-byte input exercises the extra padding block.
        assert_eq!(
            hex(sha1_digest(&[b'a'; 64])),
            "0098ba824b5c16427bd7a1122a5a442a25ec644d"
        );
    }

    #[test]
    fn parses_valid_toc_buffer() {
        // 2 descriptors: track 1 @ LBA 0, lead-out 0xAA @ LBA 15000
        let mut buf = vec![0u8; 4 + 16];
        buf[0] = 0;
        buf[1] = 18;
        buf[2] = 1;
        buf[3] = 1;
        // Track 1
        buf[4 + 1] = 0x10;
        buf[4 + 2] = 1;
        // Lead-out 0xAA at 15000 (0x00003A98)
        buf[12 + 1] = 0x10;
        buf[12 + 2] = 0xAA;
        buf[12 + 6] = 0x3A;
        buf[12 + 7] = 0x98;

        let toc = parse_cd_toc(&buf).expect("valid toc");
        assert_eq!(toc.tracks.len(), 1);
        assert_eq!(toc.tracks[0].sector_count, 15000);
    }

    #[test]
    fn decodes_cd_text_title_and_performer() {
        let mut packs = vec![0u8; 36];
        packs[0] = CD_TEXT_TITLE_PACK;
        packs[1] = 0;
        packs[2] = 0;
        packs[3] = 0;
        packs[4..14].copy_from_slice(b"Rise Album");
        packs[18] = CD_TEXT_PERFORMER_PACK;
        packs[19] = 1;
        packs[20] = 1;
        packs[21] = 0;
        packs[22..28].copy_from_slice(b"Artist");

        let info = parse_cd_text(&packs);
        assert_eq!(info.title, "Rise Album");
        assert_eq!(info.tracks.len(), 1);
        assert_eq!(info.tracks[0].artist, "Artist");
    }

    /// A drive's answer, from each track's number, start and whether it is data.
    fn answer(tracks: &[(u8, u8, bool)]) -> Vec<u8> {
        let mut answer = vec![0, tracks.len() as u8 * 8 + 2, 1, tracks.len() as u8 - 1];
        for (number, start, is_data) in tracks {
            let control = 0x10 | if *is_data { 4 } else { 0 };
            answer.extend([0, control, *number, 0, 0, 0, *start, 0]);
        }
        answer
    }

    #[test]
    fn data_tracks_are_told_apart() {
        let tracks = [
            (1, 0, false),
            (2, 30, false),
            (3, 60, true),
            (0xAA, 90, true),
        ];
        let toc = parse_cd_toc(&answer(&tracks)).expect("toc");
        let kinds: Vec<_> = toc
            .tracks
            .iter()
            .map(|t| (t.is_audio, t.sector_count))
            .collect();
        assert_eq!(kinds, [(true, 7680), (true, 7680), (false, 7680)]);
    }

    #[test]
    fn a_damaged_answer_is_no_toc() {
        assert_eq!(parse_cd_toc(&[]), None);
        assert_eq!(parse_cd_toc(&[0; 4]), None);
        // Without the end of the disc.
        assert_eq!(
            parse_cd_toc(&answer(&[(1, 0, false), (2, 30, false)])),
            None
        );
    }

    #[test]
    fn wide_text_is_decoded() {
        let mut pack = vec![0x80, 0, 0, 0x80];
        pack.extend("Björk".encode_utf16().flat_map(u16::to_be_bytes));
        pack.resize(18, 0);
        assert_eq!(parse_cd_text(&pack).title, "Björk");
        assert_eq!(parse_cd_text(&[0; 18]), CdTextInfo::default());
    }

    /// A disc of sound up to `silence`, then silence up to `data`, then data.
    fn disc(silence: i32, data: i32) -> impl FnMut(i32, i32, &mut [u8]) -> bool {
        move |first, count, bytes| {
            assert_eq!(bytes.len(), count as usize * SECTOR_BYTES);
            for (sector, bytes) in (first..).zip(bytes.chunks_exact_mut(SECTOR_BYTES)) {
                bytes.fill(u8::from(sector < silence));
                if sector >= data {
                    bytes[1..11].fill(0xFF);
                }
            }
            true
        }
    }

    fn unplaced(kinds: &[bool], lead_out_lba: i32) -> CdToc {
        let track = |(index, is_audio): (usize, &bool)| CdTocTrack {
            number: index as i32 + 1,
            start_lba: 0,
            sector_count: 0,
            is_audio: *is_audio,
        };
        CdToc {
            first_track: 1,
            last_track: kinds.len() as i32,
            lead_out_lba,
            tracks: kinds.iter().enumerate().map(track).collect(),
        }
    }

    fn places(toc: &CdToc) -> Vec<(i32, i32)> {
        let place = |track: &CdTocTrack| (track.start_lba, track.sector_count);
        toc.tracks.iter().map(place).collect()
    }

    #[test]
    fn tracks_without_a_place_share_the_sound() {
        let toc = repair_toc(unplaced(&[true, true, true], 1000), &mut disc(1000, 1000));
        assert_eq!(places(&toc), [(0, 333), (333, 333), (666, 334)]);

        // The gap before the data belongs to no track.
        let toc = repair_toc(unplaced(&[true, true, false], 2000), &mut disc(960, 1000));
        assert_eq!(places(&toc), [(0, 480), (480, 480), (1000, 1000)]);

        // A longer silence is part of the music.
        let toc = repair_toc(unplaced(&[true, false], 2000), &mut disc(100, 1000));
        assert_eq!(places(&toc), [(0, 850), (1000, 1000)]);
    }

    #[test]
    fn a_disc_that_says_where_its_tracks_are_is_not_read() {
        let mut toc = unplaced(&[true], 1000);
        toc.tracks[0].sector_count = 1000;
        assert_eq!(repair_toc(toc.clone(), &mut |_, _, _| panic!("read")), toc);
        let data = unplaced(&[false], 1000);
        assert_eq!(
            repair_toc(data.clone(), &mut |_, _, _| panic!("read")),
            data
        );
        // Nothing is known of the data on a disc that cannot be read.
        let toc = repair_toc(unplaced(&[true, false], 1000), &mut |_, _, _| false);
        assert_eq!(places(&toc), [(0, 1000), (0, 0)]);
    }

    #[test]
    fn a_full_toc_is_shortened() {
        // Sound and then a session with data, as on an enhanced CD.
        let entry = |session, control, point, [m, s, f]: [u8; 3]| {
            [session, control, 0, point, 0, 0, 0, 0, m, s, f]
        };
        let entries = [
            entry(1, 0x10, 0xA0, [1, 0, 0]),
            entry(1, 0x10, 0xA1, [2, 0, 0]),
            entry(1, 0x10, 0xA2, [5, 0, 0]),
            entry(1, 0x10, 1, [0, 2, 0]),
            entry(1, 0x10, 2, [3, 2, 10]),
            entry(1, 0x50, 0xB0, [7, 30, 0]),
            entry(2, 0x14, 0xA2, [10, 2, 0]),
            entry(2, 0x14, 3, [7, 32, 0]),
        ];
        let mut full = vec![0, 2 + 8 * 11, 1, 2];
        full.extend(entries.concat());
        let toc = parse_cd_toc(&short_toc(&full).expect("short")).expect("toc");
        assert_eq!((toc.first_track, toc.last_track), (1, 3));
        assert_eq!(toc.lead_out_lba, 10 * 60 * 75);
        let tracks: Vec<_> = toc
            .tracks
            .iter()
            .map(|t| (t.start_lba, t.is_audio))
            .collect();
        assert_eq!(tracks, [(0, true), (13_510, true), (33_750, false)]);

        full.truncate(20);
        assert_eq!(short_toc(&full), None);
        assert_eq!(short_toc(&[0]), None);
        assert_eq!(short_toc(&[0, 2, 1, 1]), None);
    }
}
