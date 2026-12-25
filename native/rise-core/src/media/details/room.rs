//! Changing a part of a large file without writing all of it again. New parts go where old ones
//! were or where there was space, and otherwise to the end, so that pictures and sound stay in place.

use std::fs::File;
use std::io::{Error, ErrorKind, Read, Result, Seek, SeekFrom, Write};
use std::ops::Range;

/// What is read into memory at once. Tags are far smaller, so a larger size is damage.
const LARGEST: u64 = 64 << 20;

pub(super) fn damaged(why: &str) -> Error {
    Error::new(ErrorKind::InvalidData, why)
}

pub(super) fn no_room() -> Error {
    Error::new(ErrorKind::Unsupported, "there is no room for longer tags")
}

pub(super) fn length_of(file: &mut impl Seek) -> Result<u64> {
    file.seek(SeekFrom::End(0))
}

pub(super) fn bytes_at(file: &mut (impl Read + Seek), at: Range<u64>) -> Result<Vec<u8>> {
    let length = at.end.saturating_sub(at.start);
    if length > LARGEST {
        return Err(damaged("a part of the file is too large"));
    }
    file.seek(SeekFrom::Start(at.start))?;
    let mut data = Vec::new();
    file.take(length).read_to_end(&mut data)?;
    if data.len() as u64 == length {
        Ok(data)
    } else {
        Err(ErrorKind::UnexpectedEof.into())
    }
}

/// Moves the rest of a file on, from its end so that nothing is overwritten before it was read.
pub(super) fn shift(file: &mut File, from: u64, by: u64) -> Result<()> {
    const PIECE: u64 = 4 << 20;
    let mut end = length_of(file)?;
    // Fails here rather than halfway when the disk is full.
    file.set_len(end + by)?;
    let mut piece = Vec::new();
    while end > from {
        let start = end.saturating_sub(PIECE).max(from);
        piece.clear();
        file.seek(SeekFrom::Start(start))?;
        file.take(end - start).read_to_end(&mut piece)?;
        file.seek(SeekFrom::Start(start + by))?;
        file.write_all(&piece)?;
        end = start;
    }
    Ok(())
}

/// Puts something in the place of a part of any other length, and moves the rest of the file.
pub(super) fn replace(file: &mut File, old: Range<u64>, new: &[u8]) -> Result<()> {
    const PIECE: u64 = 4 << 20;
    let end = old.start + new.len() as u64;
    if end > old.end {
        shift(file, old.end, end - old.end)?;
    }
    file.seek(SeekFrom::Start(old.start))?;
    file.write_all(new)?;
    if end < old.end {
        let length = length_of(file)?;
        let mut piece = Vec::new();
        let mut from = old.end;
        while from < length {
            piece.clear();
            file.seek(SeekFrom::Start(from))?;
            file.take(PIECE).read_to_end(&mut piece)?;
            file.seek(SeekFrom::Start(from - (old.end - end)))?;
            file.write_all(&piece)?;
            from += piece.len().max(1) as u64;
        }
        file.set_len(length - (old.end - end))?;
    }
    file.flush()
}

/// Where new parts can go.
pub(super) struct Room {
    /// Apart from each other, and in order.
    holes: Vec<Range<u64>>,
    /// The least that filling can take up, as it has a header.
    least: u64,
    /// The end of the file, when more can be added there.
    pub end: Option<u64>,
}

impl Room {
    pub fn new(mut holes: Vec<Range<u64>>, least: u64, end: Option<u64>) -> Self {
        holes.sort_by_key(|hole| hole.start);
        let mut apart: Vec<Range<u64>> = Vec::new();
        for hole in holes {
            match apart.last_mut() {
                Some(last) if last.end == hole.start => last.end = hole.end,
                _ => apart.push(hole),
            }
        }
        let mut room = Self {
            holes: apart,
            least,
            end,
        };
        // The file ends before what was last in it.
        if end.is_some() && room.holes.last().map(|hole| hole.end) == end {
            room.end = room.holes.pop().map(|hole| hole.start);
        }
        room
    }

    fn hole_for(&self, length: u64) -> Option<usize> {
        let least = length + self.least;
        let size = |hole: &Range<u64>| hole.end - hole.start;
        let mut holes = self.holes.iter();
        holes.position(|hole| size(hole) == length || size(hole) >= least)
    }

    /// Whether there is a place for a part before the end.
    pub fn has_hole_for(&self, length: u64) -> bool {
        self.hole_for(length).is_some()
    }

    /// Finds a place for a part, which is then taken.
    pub fn take(&mut self, length: u64) -> Result<u64> {
        if let Some(place) = self.hole_for(length) {
            let hole = &mut self.holes[place];
            let at = hole.start;
            hole.start += length;
            return Ok(at);
        }
        let end = self.end.as_mut().ok_or_else(no_room)?;
        let at = *end;
        *end += length;
        Ok(at)
    }

    /// What is left, to be filled.
    pub fn left(self) -> impl Iterator<Item = Range<u64>> {
        self.holes.into_iter().filter(|hole| !hole.is_empty())
    }
}

/// What to write where. It is worked out before anything is written, so that a file that turns out
/// to have no room is still as it was.
#[derive(Default)]
pub(super) struct Patches {
    parts: Vec<(u64, Vec<u8>)>,
    pub length: Option<u64>,
}

impl Patches {
    pub fn add(&mut self, at: u64, data: Vec<u8>) {
        self.parts.push((at, data));
    }

    pub fn write(self, file: &mut File) -> Result<()> {
        for (at, data) in self.parts {
            file.seek(SeekFrom::Start(at))?;
            file.write_all(&data)?;
        }
        if let Some(length) = self.length {
            file.set_len(length)?;
        }
        file.flush()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parts_go_into_holes_and_then_to_the_end() {
        let mut room = Room::new(vec![40..60, 10..20, 20..30, 90..100], 8, Some(100));
        assert_eq!(room.end, Some(90), "the last part is not kept");
        // The rest of these holes would be too small to fill.
        assert_eq!(room.take(15).expect("place"), 90);
        assert_eq!(room.take(12).expect("place"), 10);
        assert_eq!(room.take(20).expect("place"), 40);
        assert_eq!(room.end, Some(105));
        assert!(room.left().eq(std::iter::once(22..30)));
        assert!(Room::new(vec![0..9, 20..21], 2, None).take(8).is_err());
    }

    #[test]
    fn the_rest_of_a_file_moves_whole() {
        let folder = super::super::tests::Folder::new("shift");
        let data: Vec<u8> = (0..10_000_000_u32).map(|n| (n % 251) as u8).collect();
        for new in [vec![7; 5000], vec![7; 50], Vec::new()] {
            let path = folder.file("a", &data);
            let mut file = super::super::open(&path, true).expect("opens");
            replace(&mut file, 100..200, &new).expect("moved");
            let moved = std::fs::read(&path).expect("file");
            assert!(moved == [&data[..100], &new, &data[200..]].concat());
        }
    }
}
