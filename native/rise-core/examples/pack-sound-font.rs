//! Packs a sound font (SF2), for `playback::sound_font` to read. In three steps:
//!
//! ```sh
//! cargo run --example pack-sound-font -- font.sf2 font.raw
//! ffmpeg -f s16le -ar 44100 -ac 1 -i font.raw -compression_level 12 -exact_rice_parameters 1 \
//!     -lpc_type cholesky -lpc_passes 6 -max_prediction_order 32 -frame_size 4096 sound.flac
//! cargo run --example pack-sound-font -- font.sf2 sound.flac font.flac
//! ```

use rise_core::playback::sound_font::REST_OF_FONT;

const APPLICATION_BLOCK: u8 = 2;
const LAST_BLOCK: u8 = 0x80;

fn main() -> std::io::Result<()> {
    let files: Vec<String> = std::env::args().skip(1).collect();
    match files.as_slice() {
        [font, sound] => {
            let font = std::fs::read(font)?;
            std::fs::write(sound, &font[sound_in(&font)])
        }
        [font, sound, packed] => {
            let (font, sound) = (std::fs::read(font)?, std::fs::read(sound)?);
            let samples = sound_in(&font);
            // The mark, and the block every FLAC file starts with.
            let mut out = sound[..42].to_vec();
            out[4] &= !LAST_BLOCK;
            for (kind, rest) in [
                (APPLICATION_BLOCK, &font[..samples.start]),
                (APPLICATION_BLOCK | LAST_BLOCK, &font[samples.end..]),
            ] {
                let length = u32::try_from(rest.len() + REST_OF_FONT.len()).expect("a small font");
                out.push(kind);
                out.extend(&length.to_be_bytes()[1..]);
                out.extend(REST_OF_FONT);
                out.extend(rest);
            }
            out.extend(&sound[frames_in(&sound)..]);
            std::fs::write(packed, out)
        }
        _ => Err(std::io::Error::other(
            "font.sf2 font.raw, or font.sf2 sound.flac font.flac",
        )),
    }
}

/// Where the samples are in a sound font.
fn sound_in(font: &[u8]) -> std::ops::Range<usize> {
    let chunk = font.windows(4).position(|name| name == b"smpl");
    let start = chunk.expect("a sound font") + 8;
    let length = font[start - 4..start].try_into().map(u32::from_le_bytes);
    start..start + length.expect("four bytes") as usize
}

/// Where the sound starts in a FLAC file, after its blocks about it.
fn frames_in(flac: &[u8]) -> usize {
    let mut at = 4;
    loop {
        let [kind, a, b, c] = flac[at..at + 4].try_into().expect("four bytes");
        at += 4 + u32::from_be_bytes([0, a, b, c]) as usize;
        if kind & LAST_BLOCK != 0 {
            return at;
        }
    }
}
