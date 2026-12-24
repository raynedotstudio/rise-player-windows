//! The size at the start of WAV and AIFF files.

use std::io::{Read, Result, Seek, SeekFrom, Write};

/// The name and the size of a chunk.
const HEADER: u64 = 8;

/// Corrects a file that says it ends before its last chunks do. Older versions of this player left
/// such files behind: they added tags without counting them. A tag out there is not found when it
/// is to be replaced, so that the file would get another.
pub(super) fn mend_size(file: &mut (impl Read + Write + Seek)) -> Result<()> {
    let length = file.seek(SeekFrom::End(0))?;
    let Some((name, size)) = header(file, 0, length)? else {
        return Ok(());
    };
    let read: fn([u8; 4]) -> u32 = match &name {
        b"RIFF" => u32::from_le_bytes,
        b"FORM" => u32::from_be_bytes,
        _ => return Ok(()),
    };
    let first = HEADER + u64::from(read(size));
    let mut end = first + first % 2;
    while let Some((name, size)) = header(file, end, length)? {
        let next = end + HEADER + u64::from(read(size));
        let is_name = name.iter().all(|c| c.is_ascii_graphic() || *c == b' ');
        if !is_name || next > length {
            break;
        }
        // The last one may lack the byte that makes its size even.
        end = (next + next % 2).min(length);
    }
    let Ok(size) = u32::try_from(end.saturating_sub(HEADER)) else {
        return Ok(());
    };
    if end > first + 1 {
        file.seek(SeekFrom::Start(4))?;
        file.write_all(&match &name {
            b"RIFF" => size.to_le_bytes(),
            _ => size.to_be_bytes(),
        })?;
    }
    Ok(())
}

/// The name and size of the chunk at a place, when there is one.
fn header(
    file: &mut (impl Read + Seek),
    at: u64,
    length: u64,
) -> Result<Option<([u8; 4], [u8; 4])>> {
    if at + HEADER > length {
        return Ok(None);
    }
    file.seek(SeekFrom::Start(at))?;
    let (mut name, mut size) = ([0; 4], [0; 4]);
    file.read_exact(&mut name)?;
    file.read_exact(&mut size)?;
    Ok(Some((name, size)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Cursor;

    fn mended(file: &[u8]) -> Vec<u8> {
        let mut file = Cursor::new(file.to_vec());
        mend_size(&mut file).expect("mends");
        file.into_inner()
    }

    #[test]
    fn chunks_beyond_the_end_are_counted() {
        let mut wav = b"RIFF\x0e\0\0\0WAVEdata\x02\0\0\0ab".to_vec();
        assert_eq!(mended(&wav), wav, "a good file stays");
        wav.extend(b"id3 \x03\0\0\0xyz\0LIST\0\0\0\0");
        assert_eq!(mended(&wav)[4..8], [0x22, 0, 0, 0]);
        let aiff = b"FORM\0\0\0\x04AIFFID3 \0\0\0\x01x".to_vec();
        assert_eq!(mended(&aiff)[4..8], [0, 0, 0, 13]);
    }

    #[test]
    fn what_is_no_chunk_is_not_counted() {
        for tail in [
            &b"TAGsomething"[..],
            b"\0\0\0\0\0\0\0\0\0",
            b"id3 \xFF\0\0\0x",
            b"x",
        ] {
            let file = [&b"RIFF\x04\0\0\0WAVE"[..], tail].concat();
            assert_eq!(mended(&file), file);
        }
        assert_eq!(mended(b"RIFF"), b"RIFF");
        assert_eq!(mended(b"junk\x04\0\0\0WAVE"), b"junk\x04\0\0\0WAVE");
    }
}
