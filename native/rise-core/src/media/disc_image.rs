//! Tells the image of a DVD from that of a Blu-ray, which both end in `.iso`.

use std::fs::File;
use std::io::{Read, Seek, SeekFrom};

const SECTOR: usize = 2048;
/// Where an ISO 9660 disc describes itself.
const VOLUME: u64 = 16;
/// Far more than the top folder of any video disc takes.
const LONGEST_FOLDER: usize = 64 * SECTOR;

/// Whether the disc in an image is a Blu-ray. One that cannot be read counts as a DVD.
///
/// Every video DVD can be read as ISO 9660 and has its films in `VIDEO_TS`. Blu-rays are UDF, mostly
/// without ISO 9660 beside it.
pub fn is_blu_ray(path: &str) -> bool {
    File::open(path).is_ok_and(|mut image| {
        let has_dvd = |image: &mut File| -> std::io::Result<bool> {
            let volume = read(image, VOLUME, SECTOR)?;
            if volume.get(1..6) != Some(b"CD001") {
                return Ok(false);
            }
            // The entry of the top folder is in here: where it starts, and its size in bytes.
            let number = |at: usize| {
                let bytes = volume.get(at..at + 4).and_then(|b| b.try_into().ok());
                bytes.map_or(0, u32::from_le_bytes)
            };
            let size = usize::try_from(number(166))
                .unwrap_or(0)
                .min(LONGEST_FOLDER);
            let folder = read(image, number(158).into(), size)?;
            let name = b"\x08VIDEO_TS";
            Ok(folder.windows(name.len()).any(|part| part == name))
        };
        has_dvd(&mut image).is_ok_and(|has_dvd| !has_dvd)
    })
}

fn read(image: &mut File, sector: u64, size: usize) -> std::io::Result<Vec<u8>> {
    let mut bytes = vec![0; size];
    image.seek(SeekFrom::Start(sector * SECTOR as u64))?;
    image.read_exact(&mut bytes)?;
    Ok(bytes)
}

#[cfg(test)]
mod tests {
    use super::*;

    /// An image whose top folder, at sector 20, has one entry.
    fn image(name: &str, standard: &[u8; 5]) -> Vec<u8> {
        let mut bytes = vec![0; 21 * SECTOR];
        let volume = 16 * SECTOR;
        bytes[volume] = 1;
        bytes[volume + 1..volume + 6].copy_from_slice(standard);
        bytes[volume + 158..volume + 162].copy_from_slice(&20u32.to_le_bytes());
        bytes[volume + 166..volume + 170].copy_from_slice(&(SECTOR as u32).to_le_bytes());
        let entry = 20 * SECTOR + 32;
        bytes[entry] = name.len() as u8;
        bytes[entry + 1..entry + 1 + name.len()].copy_from_slice(name.as_bytes());
        bytes
    }

    #[test]
    fn the_image_of_a_dvd_is_told_from_a_blu_ray() {
        let path = std::env::temp_dir().join(format!("rise-image-{}.iso", std::process::id()));
        let path = path.to_str().expect("path");
        for (bytes, expected) in [
            (image("VIDEO_TS", b"CD001"), false),
            (image("BDMV", b"CD001"), true),
            (image("", b"BEA01"), true),
            // Cut off, so nothing is known of it.
            (vec![0; 100], false),
        ] {
            std::fs::write(path, bytes).expect("image");
            assert_eq!(is_blu_ray(path), expected);
        }
        std::fs::remove_file(path).expect("removed");
        assert!(!is_blu_ray(path));
    }
}
