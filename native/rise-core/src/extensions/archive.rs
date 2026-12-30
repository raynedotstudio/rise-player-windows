//! Reads the zip files that extension packages are. Every entry is given as it is listed, so that
//! two of one name can be refused; what a package does not need (encryption, archives over 4 GB)
//! is not read.

use std::io::{self, Read, Seek, SeekFrom};

use flate2::read::DeflateDecoder;

const END: [u8; 4] = *b"PK\x05\x06";
const LISTED: [u8; 4] = *b"PK\x01\x02";
const LOCAL: [u8; 4] = *b"PK\x03\x04";
const END_LENGTH: u64 = 22;
/// The archive's comment, which comes after its end record, is no longer than this.
const LONGEST_COMMENT: u64 = u16::MAX as u64;
const ENCRYPTED: u16 = 1;
const STORED: u16 = 0;
const DEFLATED: u16 = 8;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Entry {
    pub name: String,
    pub size: u64,
    packed_size: u64,
    method: u16,
    offset: u64,
}

impl Entry {
    pub fn is_folder(&self) -> bool {
        self.name.ends_with('/')
    }
}

#[derive(Debug)]
pub struct Archive<R> {
    source: R,
    entries: Vec<Entry>,
}

fn broken(reason: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, reason)
}

/// Reads numbers off the front of a record.
struct Fields<'a>(&'a [u8]);

impl<'a> Fields<'a> {
    fn bytes(&mut self, length: usize) -> io::Result<&'a [u8]> {
        if self.0.len() < length {
            return Err(broken("The archive ends too early."));
        }
        let (taken, rest) = self.0.split_at(length);
        self.0 = rest;
        Ok(taken)
    }

    fn u16(&mut self) -> io::Result<u16> {
        let bytes = self.bytes(2)?;
        Ok(u16::from_le_bytes([bytes[0], bytes[1]]))
    }

    fn u32(&mut self) -> io::Result<u32> {
        let bytes = self.bytes(4)?;
        Ok(u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]))
    }
}

impl<R: Read + Seek> Archive<R> {
    pub fn open(mut source: R) -> io::Result<Self> {
        let length = source.seek(SeekFrom::End(0))?;
        let tail_at = length.saturating_sub(END_LENGTH + LONGEST_COMMENT);
        source.seek(SeekFrom::Start(tail_at))?;
        let mut tail = Vec::new();
        source.read_to_end(&mut tail)?;
        let end = tail
            .windows(END.len())
            .rposition(|bytes| bytes == END)
            .ok_or_else(|| broken("The file is not an archive."))?;
        let mut fields = Fields(&tail[end + END.len()..]);
        // The numbers of this disk and of the one the list starts on: archives in parts are gone.
        fields.bytes(4)?;
        let (_, count) = (fields.u16()?, fields.u16()?);
        let (list_length, list_at) = (u64::from(fields.u32()?), u64::from(fields.u32()?));
        let comment = fields.u16()?;
        if fields.0.len() != usize::from(comment) {
            return Err(broken("The archive ends too early."));
        }
        if list_at + list_length > tail_at + end as u64 {
            return Err(broken("The archive's list of files is not valid."));
        }

        source.seek(SeekFrom::Start(list_at))?;
        let mut list = Vec::new();
        source.by_ref().take(list_length).read_to_end(&mut list)?;
        let mut fields = Fields(&list);
        let mut entries = Vec::with_capacity(count.into());
        while !fields.0.is_empty() {
            entries.push(read_entry(&mut fields)?);
        }
        if entries.len() != usize::from(count) {
            return Err(broken("The archive's list of files is not valid."));
        }
        Ok(Self { source, entries })
    }

    pub fn entries(&self) -> &[Entry] {
        &self.entries
    }

    /// Gives what an entry holds, unpacked, to `read`. Reading more or less than the entry is
    /// listed with is an error.
    pub fn read<W: io::Write>(&mut self, index: usize, out: &mut W) -> io::Result<()> {
        let entry = &self.entries[index];
        self.source.seek(SeekFrom::Start(entry.offset))?;
        let mut header = [0; 30];
        self.source.read_exact(&mut header)?;
        if header[..4] != LOCAL {
            return Err(broken("A file is not where the archive says."));
        }
        // The name and the extra fields come again before the data.
        let mut lengths = Fields(&header[26..]);
        let skipped = i64::from(lengths.u16()?) + i64::from(lengths.u16()?);
        self.source.seek(SeekFrom::Current(skipped))?;
        let packed = self.source.by_ref().take(entry.packed_size);
        // One byte more than there should be, to notice that there is more.
        let most = entry.size.saturating_add(1);
        let written = if entry.method == DEFLATED {
            io::copy(&mut DeflateDecoder::new(packed).take(most), out)?
        } else {
            io::copy(&mut packed.take(most), out)?
        };
        if written != entry.size {
            return Err(broken("A file does not have the length the archive says."));
        }
        Ok(())
    }

    /// An entry's bytes, when there are no more than `most`.
    pub fn bytes(&mut self, index: usize, most: u64) -> io::Result<Vec<u8>> {
        if self.entries[index].size > most {
            return Err(broken("A file in the archive is too large."));
        }
        let mut bytes = Vec::new();
        self.read(index, &mut bytes)?;
        Ok(bytes)
    }
}

fn read_entry(fields: &mut Fields<'_>) -> io::Result<Entry> {
    if fields.bytes(4)? != LISTED {
        return Err(broken("The archive's list of files is not valid."));
    }
    // The versions that made it and are needed for it.
    fields.bytes(4)?;
    let (flags, method) = (fields.u16()?, fields.u16()?);
    // Its time, date and checksum.
    fields.bytes(8)?;
    let (packed_size, size) = (fields.u32()?, fields.u32()?);
    let (name, extra, comment) = (fields.u16()?, fields.u16()?, fields.u16()?);
    // Its disk and attributes.
    fields.bytes(8)?;
    let offset = fields.u32()?;
    let name = fields.bytes(name.into())?;
    fields.bytes(usize::from(extra) + usize::from(comment))?;
    if flags & ENCRYPTED != 0 || ![STORED, DEFLATED].contains(&method) {
        return Err(broken("The archive is packed in a way that is not known."));
    }
    if [packed_size, size, offset].contains(&u32::MAX) {
        return Err(broken("The archive is too large."));
    }
    Ok(Entry {
        name: String::from_utf8(name.to_vec())
            .map_err(|_| broken("A file in the archive has a name that is not text."))?,
        size: size.into(),
        packed_size: packed_size.into(),
        method,
        offset: offset.into(),
    })
}

#[cfg(test)]
pub(super) mod tests {
    use std::io::{Cursor, Write};

    use flate2::write::DeflateEncoder;
    use flate2::Compression;

    use super::*;

    /// An archive of these files, in which names may come twice.
    pub fn zip(files: &[(&str, &[u8])]) -> Vec<u8> {
        let (mut out, mut list) = (Vec::new(), Vec::new());
        for (name, bytes) in files {
            let mut packer = DeflateEncoder::new(Vec::new(), Compression::default());
            packer.write_all(bytes).expect("pack");
            let packed = packer.finish().expect("pack");
            let offset = out.len() as u32;
            let mut shared = vec![20, 0, 0, 8, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0];
            shared.extend((packed.len() as u32).to_le_bytes());
            shared.extend((bytes.len() as u32).to_le_bytes());
            shared.extend((name.len() as u16).to_le_bytes());
            shared.extend([0, 0]);
            out.extend(LOCAL);
            out.extend(&shared);
            out.extend(name.as_bytes());
            out.extend(packed);
            list.extend(LISTED);
            list.extend([20, 0]);
            list.extend(&shared);
            list.extend([0; 10]);
            list.extend(offset.to_le_bytes());
            list.extend(name.as_bytes());
        }
        let list_at = out.len() as u32;
        out.extend(&list);
        out.extend(END);
        out.extend([0; 4]);
        out.extend((files.len() as u16).to_le_bytes());
        out.extend((files.len() as u16).to_le_bytes());
        out.extend((list.len() as u32).to_le_bytes());
        out.extend(list_at.to_le_bytes());
        out.extend([0, 0]);
        out
    }

    #[test]
    fn reads_what_was_packed() {
        let long = vec![7; 100_000];
        let bytes = zip(&[
            ("a.txt", b"one"),
            ("b/", b""),
            ("b/c", &long),
            ("a.txt", b"two"),
        ]);
        let mut archive = Archive::open(Cursor::new(&bytes)).expect("open");
        let names: Vec<_> = archive.entries().iter().map(|e| e.name.as_str()).collect();
        assert_eq!(names, ["a.txt", "b/", "b/c", "a.txt"]);
        assert!(archive.entries()[1].is_folder());
        assert_eq!(archive.bytes(0, 10).expect("read"), b"one");
        assert_eq!(archive.bytes(2, 200_000).expect("read"), long);
        assert_eq!(archive.bytes(3, 10).expect("read"), b"two");
        assert!(archive.bytes(2, 10).is_err());
    }

    #[test]
    fn damaged_archives_are_errors() {
        assert!(Archive::open(Cursor::new(b"PK not a zip")).is_err());
        assert!(Archive::open(Cursor::new(b"")).is_err());
        let bytes = zip(&[("a.txt", b"some text that is packed")]);
        for cut in 0..bytes.len() {
            assert!(Archive::open(Cursor::new(&bytes[..cut])).is_err(), "{cut}");
        }
        // No single changed byte may do more than fail.
        for at in 0..bytes.len() {
            let mut bent = bytes.clone();
            bent[at] ^= 0xFF;
            if let Ok(mut archive) = Archive::open(Cursor::new(&bent)) {
                let _ = archive.bytes(0, 1000);
            }
        }
    }
}
