//! Sound fonts (SF2): the instruments that play MIDI files.
//!
//! Nearly all of one is recorded sound, which FLAC makes a third smaller without losing anything. A
//! packed font is a FLAC file of that sound, with what comes before and after it in the font kept in
//! two application blocks. `examples/pack-sound-font.rs` makes one.

use std::io::{self, Read};
use std::sync::Arc;

use claxon::frame::{Block, FrameReader};
use claxon::input::{BufferedReader, ReadBytes};
use claxon::metadata::{MetadataBlock, MetadataBlockReader};
pub use rustysynth::SoundFont;

use crate::{CoreError, CoreResult};

const FLAC: [u8; 4] = *b"fLaC";
/// Marks the blocks that hold the rest of the font.
pub const REST_OF_FONT: [u8; 4] = *b"RSF2";

/// Reads a sound font, packed or not.
pub fn read(font: impl Read) -> CoreResult<Arc<SoundFont>> {
    const WHAT: &str = "the sound font";
    let mut font = open(font).map_err(|error| CoreError::parse(WHAT, &error))?;
    SoundFont::new(&mut font)
        .map(Arc::new)
        .map_err(|error| CoreError::parse(WHAT, &error))
}

/// The font as it was before it was packed. It is unpacked as it is read, as all of it at once would
/// take as much memory again.
fn open(mut font: impl Read) -> io::Result<impl Read> {
    let mut start = [0; 4];
    font.read_exact(&mut start)?;
    let whole = io::Cursor::new(start).chain(font);
    Ok(if start == FLAC {
        let (before, sound, after) = unpack(whole)?;
        Font::Packed(before.chain(sound).chain(after))
    } else {
        Font::Plain(whole)
    })
}

enum Font<P, U> {
    Plain(P),
    Packed(U),
}

impl<P: Read, U: Read> Read for Font<P, U> {
    fn read(&mut self, into: &mut [u8]) -> io::Result<usize> {
        match self {
            Self::Plain(font) => font.read(into),
            Self::Packed(font) => font.read(into),
        }
    }
}

type Bytes = io::Cursor<Vec<u8>>;

fn unpack<R: Read>(flac: R) -> io::Result<(Bytes, Sound<R>, Bytes)> {
    let mut flac = BufferedReader::new(flac);
    flac.skip(4)?;
    let mut rest = Vec::new();
    for block in MetadataBlockReader::new(&mut flac) {
        if let MetadataBlock::Application { id, data } = block.map_err(io::Error::other)? {
            if id == u32::from_be_bytes(REST_OF_FONT) {
                rest.push(io::Cursor::new(data));
            }
        }
    }
    let [before, after] = <[Bytes; 2]>::try_from(rest)
        .map_err(|_| io::Error::other("it holds sound and no instruments"))?;
    let sound = Sound {
        frames: FrameReader::new(flac),
        block: Block::empty(),
        bytes: io::Cursor::default(),
    };
    Ok((before, sound, after))
}

/// The sound in a FLAC file, as 16-bit samples.
struct Sound<R: Read> {
    frames: FrameReader<BufferedReader<R>>,
    block: Block,
    bytes: Bytes,
}

impl<R: Read> Read for Sound<R> {
    fn read(&mut self, into: &mut [u8]) -> io::Result<usize> {
        let read = self.bytes.read(into)?;
        if read > 0 || into.is_empty() {
            return Ok(read);
        }
        let used = std::mem::replace(&mut self.block, Block::empty()).into_buffer();
        let next = self.frames.read_next_or_eof(used);
        let Some(block) = next.map_err(io::Error::other)? else {
            return Ok(0);
        };
        self.block = block;
        let bytes = self.bytes.get_mut();
        bytes.clear();
        for &sample in self.block.channel(0) {
            let sample = i16::try_from(sample).map_err(io::Error::other)?;
            bytes.extend(sample.to_le_bytes());
        }
        self.bytes.set_position(0);
        self.bytes.read(into)
    }
}

#[cfg(test)]
mod tests {
    use sha2::{Digest, Sha256};

    use super::*;

    /// The font the player ships.
    const FONT: &str = concat!(env!("CARGO_MANIFEST_DIR"), "/../assets/GeneralUser-GS.flac");

    #[test]
    fn a_packed_font_comes_out_as_it_went_in() {
        let file = std::fs::File::open(FONT).expect("the sound font");
        let mut font = Vec::new();
        open(file)
            .expect("open")
            .read_to_end(&mut font)
            .expect("read");
        // Of GeneralUser-GS.sf2 2.0.3, as its author publishes it.
        assert_eq!(
            format!("{:x}", Sha256::digest(&font)),
            "9575028c7a1f589f5770fccc8cff2734566af40cd26ed836944e9a5152688cfe"
        );
        read(font.as_slice()).expect("the same, not packed");
        assert!(read(&font[..font.len() / 2]).is_err());
    }

    #[test]
    fn what_is_not_a_font_is_refused() {
        assert!(read(&b""[..]).is_err());
        assert!(read(&b"fLaC"[..]).is_err());
        assert!(read(&b"RIFF and nothing else"[..]).is_err());
        let mut damaged = std::fs::read(FONT).expect("the sound font");
        damaged.truncate(damaged.len() / 2);
        assert!(read(damaged.as_slice()).is_err());
    }
}
