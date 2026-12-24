//! The lyrics and credits a song's own file holds, in its tags or in a file next to it.

use std::fs;
use std::io::{Seek, SeekFrom};
use std::path::Path;

use lofty::config::{ParseOptions, WriteOptions};
use lofty::file::{AudioFile, FileType, TaggedFile, TaggedFileExt};
use lofty::flac::FlacFile;
use lofty::id3::v2::{Frame, Id3v2Tag, Id3v2Version, UnsynchronizedTextFrame};
use lofty::mp4::{Atom, AtomData, AtomIdent, Ilst, Mp4File};
use lofty::mpeg::MpegFile;
use lofty::ogg::tag::VorbisComments;
use lofty::ogg::{OpusFile, VorbisFile};
use lofty::probe::Probe;
use lofty::tag::{ItemKey, Tag, TagType};
use lofty::TextEncoding;

use super::credits::{Credits, Section};
use super::{parse_lrc, LyricLine};
use crate::error::{CoreError, CoreResult};
use crate::text::is_blank;

/// Files whose tags can take lyrics.
const EMBEDDABLE: [&str; 8] = ["mp3", "flac", "ogg", "oga", "opus", "m4a", "m4b", "mp4"];

/// The file at `path`; `None` for a stream or an address.
fn local(path: &str) -> Option<&Path> {
    let is_address = path.contains("://");
    Some(Path::new(path)).filter(|path| !is_address && path.is_file())
}

fn open(path: &str) -> Option<TaggedFile> {
    let options = ParseOptions::new().read_cover_art(false);
    // What is in a file can belie its extension.
    let probe = Probe::open(local(path)?).ok()?.options(options);
    probe.guess_file_type().ok()?.read().ok()
}

/// The lyrics that come with a song: an `.elrc` or `.lrc` file next to it, or else its tag.
pub fn read(path: &str) -> Vec<LyricLine> {
    let Some(media) = local(path) else {
        return Vec::new();
    };
    for extension in ["elrc", "lrc"] {
        // One that cannot be read is passed over.
        if let Ok(bytes) = fs::read(media.with_extension(extension)) {
            return parse_lrc(&decode(&bytes));
        }
    }
    let tagged = open(path);
    let lyrics = tagged.as_ref().and_then(embedded);
    lyrics.map(parse_lrc).unwrap_or_default()
}

/// The text of a file, which may be UTF-8 or marked as UTF-16.
fn decode(bytes: &[u8]) -> String {
    let wide = |unit: fn([u8; 2]) -> u16| {
        let units: Vec<u16> = bytes[2..]
            .chunks_exact(2)
            .map(|pair| unit([pair[0], pair[1]]))
            .collect();
        String::from_utf16_lossy(&units)
    };
    match bytes {
        [0xFF, 0xFE, ..] => wide(u16::from_le_bytes),
        [0xFE, 0xFF, ..] => wide(u16::from_be_bytes),
        [0xEF, 0xBB, 0xBF, text @ ..] => String::from_utf8_lossy(text).into_owned(),
        _ => String::from_utf8_lossy(bytes).into_owned(),
    }
}

fn embedded(file: &TaggedFile) -> Option<&str> {
    let texts = file.tags().iter().flat_map(|tag| {
        let keys = [ItemKey::Lyrics, ItemKey::UnsyncLyrics];
        keys.into_iter().filter_map(|key| tag.get_string(key))
    });
    texts.into_iter().find(|text| !is_blank(text))
}

/// A song's length in seconds; 0 when it is not known.
pub fn seconds(path: &str) -> u32 {
    let length = open(path).map(|file| file.properties().duration());
    length.map_or(0, |length| length.as_secs_f64().round() as u32)
}

/// Who made a song, by its own tags, which work offline and say what the owner of the file wants;
/// and its length in seconds.
pub fn credits(path: &str) -> (Credits, u32) {
    let Some(file) = open(path) else {
        return (Credits::default(), 0);
    };
    let mut credits = Credits::default();
    if let Some(tag) = file.primary_tag().or_else(|| file.first_tag()) {
        read_credits(tag, &mut credits);
    }
    let seconds = file.properties().duration().as_secs_f64().round() as u32;
    (credits, seconds)
}

fn read_credits(tag: &Tag, credits: &mut Credits) {
    use Section::{Performers, Production, Writers};
    let is_id3 = tag.tag_type() == TagType::Id3v2;
    // ID3's field for the lyricist reads as a writer.
    let writer = if is_id3 { "Lyricist" } else { "Songwriter" };
    // Some files list the artists one by one as well.
    let artists = if tag.get_string(ItemKey::TrackArtists).is_some() {
        ItemKey::TrackArtists
    } else {
        ItemKey::TrackArtist
    };
    for (key, section, role) in [
        (artists, Performers, "Performer"),
        (ItemKey::Conductor, Performers, "Conductor"),
        (ItemKey::Composer, Writers, "Composer"),
        (ItemKey::Lyricist, Writers, "Lyricist"),
        (ItemKey::Writer, Writers, writer),
        (ItemKey::Arranger, Writers, "Arranger"),
        (ItemKey::Producer, Production, "Producer"),
        (ItemKey::Engineer, Production, "Engineer"),
        (ItemKey::MixEngineer, Production, "Mixing"),
        (ItemKey::Remixer, Production, "Remixer"),
    ] {
        for names in tag.get_strings(key) {
            // Older ID3 separates names with a slash, which "AC/DC" has as well.
            if is_id3 && section == Writers {
                for name in names.split('/') {
                    credits.add(section, name, role);
                }
            } else {
                credits.add(section, names, role);
            }
        }
    }
}

/// Writes `lrc` into the tags of a song that has no lyrics yet, and leaves the rest of the file as
/// it is. `false` when there is nothing to do, or the file cannot take any.
pub fn embed(path: &str, lrc: &str) -> CoreResult<bool> {
    let Some(place) = local(path).filter(|_| !is_blank(lrc)) else {
        return Ok(false);
    };
    let extension = place.extension().and_then(|e| e.to_str()).unwrap_or("");
    let can_take = EMBEDDABLE.iter().any(|e| e.eq_ignore_ascii_case(extension));
    let read_only = |file: fs::Metadata| file.permissions().readonly();
    if !can_take || fs::metadata(place).map_or(true, read_only) {
        return Ok(false);
    }
    let failed = |e: &dyn std::fmt::Display| CoreError::Metadata(format!("{path}: {e}"));
    let known = open(path).ok_or_else(|| failed(&"its tags cannot be read"))?;
    if embedded(&known).is_some() {
        return Ok(false);
    }
    let mut file = fs::File::options()
        .read(true)
        .write(true)
        .open(place)
        .map_err(|e| CoreError::io(place, e))?;
    // Each kind of file is read as what it is, since the common form drops what it has no name for.
    write_into(&mut file, known.file_type(), lrc).map_err(|e| failed(&e))
}

fn write_into(
    file: &mut fs::File,
    kind: FileType,
    lrc: &str,
) -> Result<bool, Box<dyn std::error::Error>> {
    let parse = ParseOptions::new();
    let mut options = WriteOptions::new();
    let lyrics = || ("LYRICS".to_owned(), lrc.to_owned());
    macro_rules! save {
        ($media:expr) => {{
            file.seek(SeekFrom::Start(0))?;
            $media.save_to(file, options)?;
        }};
    }
    macro_rules! save_ogg {
        ($kind:ty) => {{
            let mut media = <$kind>::read_from(file, parse)?;
            let (name, value) = lyrics();
            media.vorbis_comments_mut().insert(name, value);
            save!(media);
        }};
    }
    match kind {
        FileType::Mpeg => {
            let mut media = MpegFile::read_from(file, parse)?;
            if media.id3v2().is_none() {
                media.set_id3v2(Id3v2Tag::new());
            }
            let Some(tag) = media.id3v2_mut() else {
                return Ok(false);
            };
            options.use_id3v23(tag.original_version() == Id3v2Version::V3);
            tag.insert(Frame::UnsynchronizedText(UnsynchronizedTextFrame::new(
                TextEncoding::UTF16,
                *b"XXX",
                "",
                lrc.to_owned(),
            )));
            save!(media);
        }
        FileType::Flac => {
            let mut media = FlacFile::read_from(file, parse)?;
            if media.vorbis_comments().is_none() {
                media.set_vorbis_comments(VorbisComments::new());
            }
            if let Some(tag) = media.vorbis_comments_mut() {
                let (name, value) = lyrics();
                tag.insert(name, value);
            }
            save!(media);
        }
        FileType::Vorbis => save_ogg!(VorbisFile),
        FileType::Opus => save_ogg!(OpusFile),
        FileType::Mp4 => {
            let mut media = Mp4File::read_from(file, parse)?;
            if media.ilst().is_none() {
                media.set_ilst(Ilst::new());
            }
            if let Some(tag) = media.ilst_mut() {
                let place = AtomIdent::Fourcc(*b"\xA9lyr");
                tag.insert(Atom::new(place, AtomData::UTF8(lrc.to_owned())));
            }
            save!(media);
        }
        _ => return Ok(false),
    }
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::media::tags::{write_media_tags, TagEdit};
    use lofty::id3::v2::{ExtendedTextFrame, KeyValueFrame, TextInformationFrame};
    use lofty::tag::TagExt;
    use std::borrow::Cow;
    use std::path::PathBuf;

    struct Folder(PathBuf);

    impl Folder {
        fn new(name: &str) -> Self {
            let folder =
                std::env::temp_dir().join(format!("rise-lyrics-{name}-{}", std::process::id()));
            fs::create_dir_all(&folder).expect("folder");
            Self(folder)
        }

        fn song(&self) -> String {
            let song = self.0.join("song.mp3");
            let mut frame = [0u8; 417];
            frame[..4].copy_from_slice(&[0xFF, 0xFB, 0x90, 0x00]);
            fs::write(&song, frame.repeat(120)).expect("song");
            song.to_str().expect("path").to_owned()
        }

        fn write(&self, name: &str, bytes: &[u8]) {
            fs::write(self.0.join(name), bytes).expect("write");
        }
    }

    impl Drop for Folder {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn texts(path: &str) -> Vec<String> {
        read(path).into_iter().map(|line| line.text).collect()
    }

    #[test]
    fn a_file_next_to_the_song_comes_before_its_tag() {
        let folder = Folder::new("sidecar");
        let song = folder.song();
        assert!(read(&song).is_empty());
        assert!(embed(&song, "[00:01.00]Tag").expect("embed"));
        assert_eq!(texts(&song), ["Tag"]);
        folder.write("song.lrc", b"\xEF\xBB\xBF[00:01.00]Line");
        assert_eq!(texts(&song), ["Line"]);
        let wide = "\u{FEFF}[00:01.00]Wörd".encode_utf16();
        folder.write(
            "song.elrc",
            &wide.flat_map(u16::to_le_bytes).collect::<Vec<_>>(),
        );
        assert_eq!(texts(&song), ["Wörd"]);
        assert!(read("https://example.com/song.mp3").is_empty());
    }

    #[test]
    fn embedding_keeps_everything_else_and_never_replaces_lyrics() {
        let folder = Folder::new("embed");
        let song = folder.song();
        let mut tag = Id3v2Tag::new();
        tag.insert(Frame::UserText(ExtendedTextFrame::new(
            TextEncoding::UTF8,
            "MY OWN FIELD",
            "kept",
        )));
        let mut options = WriteOptions::new();
        options.use_id3v23(true);
        tag.save_to_path(&song, options).expect("tag");
        let sound = fs::read(&song).expect("song");
        let sound = &sound[sound.len() - 50_000..];

        assert!(embed(&song, "[00:01.00]One").expect("embed"));
        assert!(!embed(&song, "[00:01.00]Two").expect("again"));
        assert_eq!(texts(&song), ["One"]);
        let after = fs::read(&song).expect("song");
        assert!(after.ends_with(sound));
        assert_eq!(after[3], 3, "the version of the tag changed");
        let mut file = fs::File::open(&song).expect("open");
        let media = MpegFile::read_from(&mut file, ParseOptions::new()).expect("read");
        let kept = media
            .id3v2()
            .and_then(|tag| tag.get_user_text("MY OWN FIELD"));
        assert_eq!(kept, Some("kept"));
        drop(file);

        folder.write("notes.txt", b"x");
        let notes = folder.0.join("notes.txt");
        assert!(!embed(notes.to_str().expect("path"), "[00:01.00]a").expect("text"));
        assert!(!embed("https://a/b.mp3", "[00:01.00]a").expect("address"));
    }

    #[test]
    fn credits_come_from_the_tags() {
        let folder = Folder::new("credits");
        let song = folder.song();
        assert!(credits(&song).0.is_empty());
        let edit = TagEdit {
            artist: Some("AC/DC".into()),
            ..TagEdit::default()
        };
        write_media_tags(Path::new(&song), &edit, None).expect("artist");
        let mut file = fs::File::open(&song).expect("open");
        let mut media = MpegFile::read_from(&mut file, ParseOptions::new()).expect("read");
        drop(file);
        let tag = media.id3v2_mut().expect("tag");
        for (id, names) in [("TCOM", "One/Two"), ("TEXT", "Three")] {
            tag.insert(Frame::Text(TextInformationFrame::new(
                lofty::id3::v2::FrameId::Valid(Cow::Borrowed(id)),
                TextEncoding::UTF8,
                names,
            )));
        }
        let involved = vec![(Cow::Borrowed("producer"), Cow::Borrowed("Four"))];
        tag.insert(Frame::KeyValue(KeyValueFrame::new(
            lofty::id3::v2::FrameId::Valid(Cow::Borrowed("TIPL")),
            TextEncoding::UTF8,
            involved,
        )));
        tag.save_to_path(&song, WriteOptions::new()).expect("save");

        let (credits, seconds) = credits(&song);
        assert_eq!(seconds, 3);
        let people = credits.people();
        assert_eq!(people.performers[0].name, "AC/DC");
        let writers = people.writers.iter();
        let writers: Vec<_> = writers.map(|p| (&*p.name, &*p.roles[0])).collect();
        assert_eq!(
            writers,
            [
                ("One", "Composer"),
                ("Two", "Composer"),
                ("Three", "Lyricist")
            ]
        );
        assert_eq!(people.production[0].name, "Four");
    }
}
