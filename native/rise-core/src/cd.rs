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
}
