use std::io::Write;
use std::path::PathBuf;

use super::*;

/// A folder that goes away with the test.
pub(super) struct Folder(PathBuf);

impl Folder {
    pub fn new(name: &str) -> Self {
        let folder =
            std::env::temp_dir().join(format!("rise_details_{name}_{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        Self(folder)
    }

    pub fn file(&self, name: &str, data: &[u8]) -> PathBuf {
        let path = self.0.join(name);
        std::fs::write(&path, data).expect("file");
        path
    }
}

impl Drop for Folder {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

/// Cuts a file short, and changes each of its bytes: it may be refused, but nothing may panic.
pub(super) fn survives_damage(name: &str, data: &[u8]) {
    let folder = Folder::new(&format!("damage_{name}"));
    let path = folder.file(name, data);
    let mut file = open(&path, true).expect("opens");
    let mut try_it = |data: &[u8]| {
        file.set_len(0).expect("empties");
        file.rewind().expect("rewinds");
        file.write_all(data).expect("writes");
        let _ = change(&path, &mut file, &full());
        let _ = Tagged::read(&path, &mut file, false);
    };
    for length in 0..data.len() {
        try_it(&data[..length]);
    }
    for place in 0..data.len() {
        for value in [0, 0x7F, 0xFF] {
            let mut data = data.to_vec();
            data[place] = value;
            try_it(&data);
        }
    }
}

pub(super) fn mp3() -> Vec<u8> {
    let mut frame = [0_u8; 417];
    frame[..4].copy_from_slice(&[0xFF, 0xFB, 0x90, 0x00]);
    frame.repeat(20)
}

fn wav() -> Vec<u8> {
    let format = [1, 0, 1, 0, 0x44, 0xAC, 0, 0, 0x44, 0xAC, 0, 0, 1, 0, 8, 0];
    let parts = [
        &b"RIFF"[..],
        &136_u32.to_le_bytes(),
        b"WAVEfmt ",
        &16_u32.to_le_bytes(),
        &format,
        b"data",
        &100_u32.to_le_bytes(),
        &[128; 100],
    ];
    parts.concat()
}

/// An ID3v2.3 tag with these text frames.
fn older_tag(frames: &[(&str, &str)]) -> Vec<u8> {
    let frame = |(name, text): &(&str, &str)| {
        let size = u32::try_from(text.len() + 1).expect("short");
        [
            name.as_bytes(),
            &size.to_be_bytes(),
            &[0, 0, 0],
            text.as_bytes(),
        ]
        .concat()
    };
    let frames: Vec<u8> = frames.iter().flat_map(frame).collect();
    let size = u32::try_from(frames.len()).expect("short");
    let size = [21, 14, 7, 0].map(|shift| (size >> shift & 0x7F) as u8);
    [&b"ID3\x03\0\0"[..], &size, &frames].concat()
}

pub(super) fn full() -> Edit {
    let some = |text: &str| Some(text.to_owned());
    Edit {
        title: some("Title"),
        subtitle: some("Subtitle"),
        artist: some("One, Two, Three"),
        album: some("Album"),
        album_artist: some("Various"),
        composers: some("Composer"),
        conductor: some("Conductor"),
        genres: some("Rock; Jazz"),
        grouping: some("Group"),
        copyright: some("Someone"),
        comment: some("Comment"),
        lyrics: some("First\nSecond"),
        description: some("Description"),
        directors: some("Director; Other"),
        producers: some("Producer"),
        writers: some("Writer"),
        publisher: some("Studio"),
        encoded_by: some("Encoder"),
        age_rating: some("PG-13"),
        keywords: some("One; Two"),
        show: some("Show"),
        network: some("Network"),
        season: some("2"),
        episode: some("5"),
        year: some("1997"),
        track: some("3"),
        track_count: some("12"),
        disc: some("1"),
        disc_count: some("2"),
        beats_per_minute: some("120"),
        rating: Some(4.0),
        artwork: Some(encode_base64(&[0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6])),
    }
}

#[test]
fn an_edit_is_read_back_and_can_be_removed() {
    let folder = Folder::new("edit");
    for path in [folder.file("a.mp3", &mp3()), folder.file("a.wav", &wav())] {
        write(&path, &full()).expect("written");
        let details = read(&path).expect("read");
        assert_eq!(details.artist, "One; Two; Three");
        assert_eq!(details.genres, "Rock; Jazz");
        assert_eq!(details.lyrics, "First\nSecond");
        assert_eq!((details.year, details.beats_per_minute), (1997, 120));
        assert_eq!((details.track, details.track_count), (3, 12));
        assert_eq!((details.disc, details.disc_count), (1, 2));
        assert_eq!(details.rating, Some(4.0));
        assert_eq!(details.artwork, full().artwork);
        assert_eq!(details.description, "Description");
        assert_eq!(details.directors, "Director; Other");
        assert_eq!(details.writers, "Writer");
        assert_eq!(details.publisher, "Studio");
        assert_eq!(details.age_rating, "PG-13");
        assert_eq!(details.keywords, "One; Two");
        assert_eq!((details.season, details.episode), (2, 5));
        let nothing = Edit {
            title: Some(String::new()),
            track: Some("no number".to_owned()),
            rating: Some(0.0),
            artwork: Some(String::new()),
            ..Edit::default()
        };
        write(&path, &nothing).expect("written");
        let less = read(&path).expect("read");
        assert_eq!(
            (less.title.as_str(), less.track, less.rating),
            ("", 0, None)
        );
        assert_eq!(
            (less.artwork, less.album, less.track_count),
            (None, details.album, 12)
        );
    }
}

#[test]
fn an_edit_that_changes_nothing_leaves_the_file_alone() {
    let folder = Folder::new("same");
    let tag = older_tag(&[
        ("TPE1", "Earth, Wind & Fire"),
        ("TYER", "1975"),
        ("TDAT", "0205"),
    ]);
    let file = [tag, mp3()].concat();
    let path = folder.file("a.mp3", &file);
    let same = Edit {
        artist: Some("Earth, Wind & Fire".to_owned()),
        year: Some("1975".to_owned()),
        rating: Some(-1.0),
        album: Some(String::new()),
        ..Edit::default()
    };
    write(&path, &same).expect("nothing to do");
    assert_eq!(std::fs::read(&path).expect("read"), file);
}

#[test]
fn an_older_tag_stays_one_unless_that_would_lose_something() {
    let folder = Folder::new("older");
    let title = Edit {
        title: Some("New".to_owned()),
        ..Edit::default()
    };
    for (extra, version) in [("TSRC", 3), ("TSOP", 4)] {
        let tag = older_tag(&[("TPE1", "One/Two"), (extra, "kept")]);
        let path = folder.file("a.mp3", &[tag, mp3()].concat());
        write(&path, &title).expect("written");
        let file = std::fs::read(&path).expect("read");
        assert_eq!(file[3], version, "{extra}");
        let has = |text: &[u8]| file.windows(text.len()).any(|part| part == text);
        assert!(has(extra.as_bytes()) && has(b"kept"), "{extra}");
        assert_eq!(read(&path).expect("read").title, "New");
    }
}

#[test]
fn metadata_is_copied_to_another_format() {
    let folder = Folder::new("copy");
    let (from, to) = (folder.file("a.mp3", &mp3()), folder.file("b.wav", &wav()));
    write(&from, &full()).expect("written");
    copy(&from, &to).expect("copied");
    let (a, b) = (read(&from).expect("read"), read(&to).expect("read"));
    let alike = Details {
        duration_ms: a.duration_ms,
        kbps: a.kbps,
        ..b
    };
    assert_eq!(a, alike);
}

#[test]
fn what_is_not_known_is_left_alone() {
    let folder = Folder::new("unknown");
    let path = folder.file(
        "a.mkv",
        b"not a sound file at all, but long enough to look at",
    );
    assert!(matches!(read(&path), Err(CoreError::Unsupported(_))));
    assert!(matches!(
        write(&path, &full()),
        Err(CoreError::Unsupported(_))
    ));
    let missing = folder.0.join("missing.mp3");
    assert!(matches!(read(&missing), Err(CoreError::NotFound(_))));
}
