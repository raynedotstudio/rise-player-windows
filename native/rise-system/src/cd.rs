//! Audio CDs in a drive. The libmpv the player ships with cannot read them, so each track is
//! given to it as a WAV file ([`TrackStream`]).

use std::ops::Range;
use std::path::{Component, Path};

use rise_core::cd::{self, CdTextInfo, CdToc, SECTOR_BYTES};
use rise_core::media::{formats, source};
use rise_core::playback::wav::{self, Format, Source, HEADER_BYTES};
use rise_core::{CoreError, CoreResult};
use serde::Serialize;

use crate::refused;

/// Sectors of sound in a second.
const SECTORS_PER_SECOND: i64 = 75;
const SAMPLE_RATE: u32 = 44_100;
/// How many sectors are read from the disc at once.
const CACHE_SECTORS: i32 = 16;

/// A drive with a disc in it.
#[derive(Debug)]
pub struct Drive(sys::Drive);

impl Drive {
    /// `name` is the drive's, however it is written: `E:`, `e:\` or `/dev/sr0`.
    pub fn open(name: &str) -> CoreResult<Self> {
        let device =
            source::drive_name(name).ok_or_else(|| refused(format!("{name} is not a drive")))?;
        sys::Drive::open(&device).map(Self)
    }

    /// The disc's table of contents. Places that a drive leaves out are worked out from the disc.
    pub fn read_toc(&self) -> CoreResult<CdToc> {
        let toc = cd::parse_cd_toc(&self.0.toc()?)
            .ok_or_else(|| refused("The disc table of contents could not be read."))?;
        Ok(cd::repair_toc(toc, &mut |first, count, buffer| {
            self.read_sectors(first, count, buffer)
        }))
    }

    /// The names stored on the disc, empty when it has none or the drive cannot read them.
    pub fn read_text(&self) -> CdTextInfo {
        let answer = self.0.cd_text().unwrap_or_default();
        cd::parse_cd_text(text_packs(&answer))
    }

    /// Fills `buffer` with raw sectors of sound. False when the drive cannot read them.
    pub fn read_sectors(&self, first: i32, count: i32, buffer: &mut [u8]) -> bool {
        let Ok(sectors) = usize::try_from(count) else {
            return false;
        };
        match buffer.get_mut(..sectors * SECTOR_BYTES) {
            Some(buffer) if first >= 0 && sectors > 0 => self.0.read(first, buffer),
            _ => false,
        }
    }
}

/// The packs in a drive's answer: a length that counts the rest of the four bytes before them.
fn text_packs(answer: &[u8]) -> &[u8] {
    const PACK_BYTES: usize = 18;
    let Some(packs) = answer.get(4..) else {
        return &[];
    };
    let length = usize::from(u16::from_be_bytes([answer[0], answer[1]])).saturating_sub(2);
    let length = length.min(packs.len());
    &packs[..length - length % PACK_BYTES]
}

/// An audio CD, as a shell lists it.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AudioCd {
    /// What MusicBrainz knows the disc by.
    pub disc_id: String,
    pub text: CdTextInfo,
    pub tracks: Vec<AudioCdTrack>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AudioCdTrack {
    pub number: i32,
    /// In milliseconds.
    pub duration: i64,
    /// The address it is played by.
    pub path: String,
}

/// What a disc holds.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum DiscKind {
    /// It has sound, and maybe data too.
    AudioCd,
    Dvd,
    BluRay,
    /// Files, or something the player does not know.
    Data,
}

/// A drive for discs.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct OpticalDrive {
    /// As [`Drive::open`] takes it.
    pub name: String,
    /// `None` while there is no disc in it, or while it is still spinning up.
    pub disc: Option<DiscKind>,
}

/// The drives for discs of this computer. macOS only knows of those with a disc in them.
pub fn drives() -> Vec<OpticalDrive> {
    let with_disc = |name: String| OpticalDrive {
        disc: disc_in(&name),
        name,
    };
    sys::drives().into_iter().map(with_disc).collect()
}

/// The discs that can be played.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Inserted {
    /// The drive with an audio CD in it.
    pub audio_cd: Option<String>,
    /// The address of the DVD or Blu-ray in a drive.
    pub video: Option<String>,
    /// That disc is a Blu-ray.
    pub is_blu_ray: bool,
    /// There is a drive to put one in.
    pub has_drive: bool,
}

/// Looks for discs in all drives, which can wait for one to spin up.
pub fn inserted() -> Inserted {
    playable(&drives())
}

fn playable(drives: &[OpticalDrive]) -> Inserted {
    let mut audio = drives
        .iter()
        .filter(|it| it.disc == Some(DiscKind::AudioCd));
    let is_video = |it: &&OpticalDrive| matches!(it.disc, Some(DiscKind::Dvd | DiscKind::BluRay));
    let video = drives.iter().find(is_video);
    Inserted {
        audio_cd: audio.next().map(|drive| drive.name.clone()),
        video: video.and_then(OpticalDrive::address),
        is_blu_ray: video.is_some_and(|drive| drive.disc == Some(DiscKind::BluRay)),
        has_drive: !drives.is_empty(),
    }
}

impl OpticalDrive {
    /// What its disc is played by.
    fn address(&self) -> Option<String> {
        let scheme = match self.disc? {
            DiscKind::AudioCd => "cdda",
            DiscKind::Dvd => "dvd",
            DiscKind::BluRay => "bd",
            DiscKind::Data => return None,
        };
        Some(source::disc_address(scheme, &self.name, None))
    }
}

/// What to open for something the system started the app with: an address, a file, or a disc by its
/// drive, its folder or one of its tracks. `None` for anything that cannot be played.
pub fn opened_with(argument: &str) -> Option<String> {
    let given = argument.trim().trim_matches('"');
    let kinds = source::kinds_of(given);
    if given.is_empty() || kinds & (source::is::STREAM | source::is::DISC) != 0 {
        return (!given.is_empty()).then(|| given.to_owned());
    }
    let path = Path::new(given);
    // Such as `E:` of `E:\Track01.cda`. Other systems do not show a disc as part of a path.
    let drive = path.components().next().and_then(|root| match root {
        Component::Prefix(drive) => source::drive_name(drive.as_os_str().to_str()?),
        _ => None,
    });
    if formats::extension_of(given) == ".cda" {
        return Some(source::disc_address("cdda", &drive?, None));
    }
    if path.is_dir() {
        let inserted = drives()
            .into_iter()
            .find(|it| Some(&it.name) == drive.as_ref());
        let address = inserted.and_then(|drive| drive.address());
        return address.or_else(|| video_address(path));
    }
    formats::is_media_file(given).then(|| given.to_owned())
}

/// Opens a drive to take its disc out. What plays from it has to be closed first.
pub fn eject(name: &str) -> CoreResult<()> {
    let device =
        source::drive_name(name).ok_or_else(|| refused(format!("{name} is not a drive")))?;
    sys::eject(&device)
}

/// What is in a drive: `None` when it has no disc, or is no drive.
pub fn disc_in(name: &str) -> Option<DiscKind> {
    let device = source::drive_name(name)?;
    let files = sys::folder(&device);
    if let Some(kind) = files.as_deref().and_then(video_in) {
        return Some(kind);
    }
    let toc = cd::parse_cd_toc(&sys::Drive::open(&device).ok()?.toc().ok()?)?;
    let has_sound = toc.tracks.iter().any(|track| track.is_audio);
    Some(if has_sound {
        DiscKind::AudioCd
    } else {
        DiscKind::Data
    })
}

/// The kind of video disc with these files.
fn video_in(folder: &Path) -> Option<DiscKind> {
    if folder.join("BDMV").is_dir() {
        Some(DiscKind::BluRay)
    } else {
        let is_dvd = folder.join("VIDEO_TS").is_dir();
        is_dvd.then_some(DiscKind::Dvd)
    }
}

/// The address that plays the video disc whose files are in a folder, which can be the disc's own
/// `VIDEO_TS` or `BDMV`.
pub fn video_address(folder: &Path) -> Option<String> {
    let is_inside = folder.join("VIDEO_TS.IFO").is_file() || folder.join("index.bdmv").is_file();
    let above = folder.parent().filter(|_| is_inside);
    let disc = [Some(folder), above].into_iter().flatten();
    let (disc, kind) = disc
        .filter_map(|folder| Some((folder, video_in(folder)?)))
        .next()?;
    let scheme = if kind == DiscKind::Dvd { "dvd" } else { "bd" };
    Some(source::disc_address(scheme, disc.to_str()?, None))
}

/// Reads the audio CD in a drive. One with only data on it has no tracks.
pub fn read(drive: &str) -> CoreResult<AudioCd> {
    let disc = Drive::open(drive)?;
    let toc = disc.read_toc()?;
    Ok(AudioCd {
        disc_id: cd::compute_musicbrainz_disc_id(&toc),
        text: disc.read_text(),
        tracks: tracks_of(&toc, drive),
    })
}

fn tracks_of(toc: &CdToc, drive: &str) -> Vec<AudioCdTrack> {
    let playable = toc
        .tracks
        .iter()
        .filter(|t| t.is_audio && t.sector_count > 0);
    playable
        .map(|track| AudioCdTrack {
            number: track.number,
            duration: i64::from(track.sector_count) * 1000 / SECTORS_PER_SECOND,
            path: source::disc_address("cdda", drive, u32::try_from(track.number).ok()),
        })
        .collect()
}

/// Reads raw sectors into a buffer: the first and how many. False when it cannot.
pub type Read = dyn FnMut(i32, i32, &mut [u8]) -> bool + Send;

/// A track as a WAV file that can be read from anywhere.
pub struct TrackStream {
    read: Box<Read>,
    header: [u8; HEADER_BYTES],
    /// Where the track is on the disc.
    sectors: Range<i32>,
    position: u64,
    cache: Vec<u8>,
    /// The sectors of the disc in `cache`.
    cached: Range<i32>,
}

impl std::fmt::Debug for TrackStream {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("TrackStream")
            .field("sectors", &self.sectors)
            .field("position", &self.position)
            .finish_non_exhaustive()
    }
}

impl TrackStream {
    /// Opens the track an address names, such as `cdda://?device=E:&track=3`.
    pub fn open(address: &str) -> CoreResult<Self> {
        let disc = source::disc_of(address);
        let (Some(device), Some(number)) = (disc.device, disc.track) else {
            return Err(CoreError::InvalidArgument(
                "the address names no track".into(),
            ));
        };
        let drive = Drive::open(&device)?;
        let toc = drive.read_toc()?;
        let track = toc.tracks.iter().find(|track| {
            u32::try_from(track.number) == Ok(number) && track.is_audio && track.sector_count > 0
        });
        let track =
            track.ok_or_else(|| refused(format!("Audio CD track {number} was not found.")))?;
        Ok(Self::new(
            track.start_lba..track.start_lba + track.sector_count,
            Box::new(move |first, count, buffer| drive.read_sectors(first, count, buffer)),
        ))
    }

    /// The track in these sectors of a disc, which `read` reads.
    pub fn new(sectors: Range<i32>, read: Box<Read>) -> Self {
        Self {
            read,
            header: wav::header(
                Format::Whole,
                SAMPLE_RATE,
                sectors.len() as u32 * SECTOR_BYTES as u32,
            ),
            sectors,
            position: 0,
            cache: vec![0; CACHE_SECTORS as usize * SECTOR_BYTES],
            cached: 0..0,
        }
    }
}

impl Source for TrackStream {
    fn len(&self) -> u64 {
        (HEADER_BYTES + self.sectors.len() * SECTOR_BYTES) as u64
    }

    fn position(&mut self) -> &mut u64 {
        &mut self.position
    }

    fn here(&mut self) -> Option<&[u8]> {
        let position = self.position as usize;
        let Some(position) = position.checked_sub(HEADER_BYTES) else {
            return Some(&self.header[position..]);
        };
        let sector = self.sectors.start + (position / SECTOR_BYTES) as i32;
        if !self.cached.contains(&sector) {
            let count = CACHE_SECTORS.min(self.sectors.end - sector);
            self.cached = 0..0;
            let buffer = &mut self.cache[..count as usize * SECTOR_BYTES];
            if !(self.read)(sector, count, buffer) {
                return None;
            }
            self.cached = sector..sector + count;
        }
        let start = (sector - self.cached.start) as usize * SECTOR_BYTES;
        let end = self.cached.len() * SECTOR_BYTES;
        Some(&self.cache[start + position % SECTOR_BYTES..end])
    }
}

#[cfg(windows)]
#[path = "cd/windows.rs"]
mod sys;

#[cfg(target_os = "linux")]
#[path = "cd/linux.rs"]
mod sys;

#[cfg(target_os = "macos")]
#[path = "cd/macos.rs"]
mod sys;

#[cfg(not(any(windows, target_os = "linux", target_os = "macos")))]
#[path = "cd/none.rs"]
mod sys;

#[cfg(test)]
mod tests {
    use rise_core::cd::CdTocTrack;

    use super::*;

    /// A track of `count` sectors from 100, each filled with its number. Those from `scratch` on
    /// cannot be read.
    fn stream(count: i32, scratch: i32) -> TrackStream {
        TrackStream::new(
            100..100 + count,
            Box::new(move |first, count, buffer| {
                for (sector, bytes) in (first..).zip(buffer.chunks_exact_mut(SECTOR_BYTES)) {
                    bytes.fill(sector as u8);
                }
                first + count <= scratch
            }),
        )
    }

    #[test]
    fn a_track_reads_as_a_wav_file() {
        let mut track = stream(20, i32::MAX);
        let length = HEADER_BYTES + 20 * SECTOR_BYTES;
        assert_eq!(track.len(), length as u64);
        let mut file = vec![0; length + 10];
        assert_eq!(track.read(&mut file), Some(length));
        assert_eq!((&file[..4], &file[8..16]), (&b"RIFF"[..], &b"WAVEfmt "[..]));
        assert_eq!(file[40..44], (20 * SECTOR_BYTES as u32).to_le_bytes());
        for (sector, bytes) in (100..).zip(file[HEADER_BYTES..length].chunks(SECTOR_BYTES)) {
            assert!(bytes.iter().all(|byte| *byte == sector), "{sector}");
        }
        assert_eq!(track.read(&mut file), Some(0));
    }

    #[test]
    fn it_is_read_from_anywhere() {
        let mut track = stream(40, i32::MAX);
        let mut bytes = [0; 4];
        for sector in [30_u8, 2, 39] {
            let end = HEADER_BYTES + (usize::from(sector) + 1) * SECTOR_BYTES;
            assert!(track.seek(end as u64 - 2));
            let last = sector == 39;
            assert_eq!(track.read(&mut bytes), Some(if last { 2 } else { 4 }));
            assert_eq!(bytes[..2], [100 + sector; 2]);
            assert!(last || bytes[2..] == [101 + sector; 2]);
        }
        assert!(!track.seek(track.len() + 1));
        assert!(track.seek(42) && track.read(&mut bytes) == Some(4));
        assert_eq!(bytes[2..], [100, 100]);
    }

    #[test]
    fn a_scratch_gives_what_came_before_it() {
        let mut track = stream(32, 116);
        let mut bytes = vec![0; HEADER_BYTES + 32 * SECTOR_BYTES];
        let readable = HEADER_BYTES + 16 * SECTOR_BYTES;
        assert_eq!(track.read(&mut bytes), Some(readable));
        assert_eq!(track.read(&mut bytes), None);
    }

    #[test]
    fn text_is_taken_out_of_the_answer() {
        assert!(text_packs(&[]).is_empty());
        assert!(text_packs(&[0, 2, 0, 0]).is_empty());
        let mut answer = vec![0, 38, 1, 1];
        answer.extend([7; 50]);
        assert_eq!(text_packs(&answer), [7; 36]);
        answer[0] = 200;
        assert_eq!(text_packs(&answer), [7; 36]);
    }

    #[test]
    fn a_video_disc_is_known_by_its_folders() {
        let folder = std::env::temp_dir().join(format!("rise-disc-{}", std::process::id()));
        std::fs::create_dir_all(folder.join("VIDEO_TS")).expect("folder");
        assert_eq!(video_in(&folder), Some(DiscKind::Dvd));
        let address = video_address(&folder);
        assert_eq!(
            address,
            Some(source::disc_address(
                "dvd",
                folder.to_str().expect("path"),
                None
            ))
        );
        // The films' own folder stands for the disc.
        let films = folder.join("VIDEO_TS");
        assert_eq!(video_address(&films), None);
        std::fs::write(films.join("VIDEO_TS.IFO"), "").expect("file");
        assert_eq!(video_address(&films), address);
        std::fs::create_dir_all(folder.join("BDMV")).expect("folder");
        assert_eq!(video_in(&folder), Some(DiscKind::BluRay));
        std::fs::remove_dir_all(&folder).expect("remove");
        assert_eq!(video_in(&folder), None);
    }

    #[test]
    fn a_disc_is_found_in_its_drive() {
        let drive = |name: &str, disc| OpticalDrive {
            name: name.into(),
            disc,
        };
        assert_eq!(playable(&[]), Inserted::default());
        let drives = [
            drive("D:", Some(DiscKind::Data)),
            drive("E:", Some(DiscKind::BluRay)),
            drive("F:", Some(DiscKind::AudioCd)),
        ];
        let found = playable(&drives);
        assert_eq!(found.audio_cd.as_deref(), Some("F:"));
        assert_eq!(found.video.as_deref(), Some("bd://?device=E:"));
        assert!(found.has_drive && found.is_blu_ray);
        assert!(!playable(&[drive("D:", Some(DiscKind::Dvd))]).is_blu_ray);
        assert!(playable(&drives[..1]).has_drive);
    }

    #[test]
    fn what_the_app_was_started_with_is_opened() {
        let stream = "https://a.example/song.mp3";
        assert_eq!(opened_with(stream).as_deref(), Some(stream));
        let song = opened_with("\"C:/Music/Song.mp3\"");
        assert_eq!(song.as_deref(), Some("C:/Music/Song.mp3"));
        assert_eq!(opened_with("C:/Music/Notes.txt"), None);
        assert_eq!(opened_with(" "), None);
        #[cfg(windows)]
        assert_eq!(
            opened_with(r"e:\Track01.cda").as_deref(),
            Some("cdda://?device=E:")
        );
    }

    #[test]
    fn drives_are_listed() {
        for drive in drives() {
            assert_eq!(source::drive_name(&drive.name), Some(drive.name));
        }
        assert_eq!(disc_in("Drive"), None);
        assert_eq!(disc_in("/dev/none"), None);
    }

    #[test]
    fn only_sound_is_listed() {
        let track = |number, sector_count, is_audio| CdTocTrack {
            number,
            start_lba: 0,
            sector_count,
            is_audio,
        };
        let toc = CdToc {
            first_track: 1,
            last_track: 3,
            lead_out_lba: 0,
            tracks: vec![track(1, 150, true), track(2, 0, true), track(3, 90, false)],
        };
        let listed = [AudioCdTrack {
            number: 1,
            duration: 2000,
            path: "cdda://?device=E:&track=1".into(),
        }];
        assert_eq!(tracks_of(&toc, r"e:\"), listed);
    }

    #[test]
    fn what_is_no_drive_is_refused() {
        assert!(Drive::open("Drive").is_err());
        assert!(eject("Drive").is_err());
        assert!(TrackStream::open("cdda://?device=E:").is_err());
    }
}
