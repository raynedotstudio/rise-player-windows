//! All the metadata of a sound or video file, for the properties window: reading it, editing it, and copying
//! it to a converted file.
//!
//! An edit only touches what it changes. Everything else in the file's tags stays as it was,
//! including what is not known here, so these work on each format's own tag rather than on
//! `lofty`'s common one, which cannot hold everything.

pub mod album;
mod ape;
mod apple;
mod asf;
mod avi;
mod chunks;
mod id3;
mod matroska;
mod movie;
pub mod numbering;
mod program;
mod room;
mod small;
pub mod subtitles;
mod theora;
pub mod values;
pub mod window;
mod xiph;

use std::fs::{File, OpenOptions};
use std::io::{BufReader, Read, Seek};
use std::path::Path;
use std::time::Duration;

use lofty::aac::AacFile;
use lofty::ape::ApeFile;
use lofty::config::{ParseOptions, WriteOptions};
use lofty::error::{FileEncodingError, FileParseError};
use lofty::file::{AudioFile, FileType};
use lofty::flac::FlacFile;
use lofty::iff::aiff::AiffFile;
use lofty::iff::wav::WavFile;
use lofty::mp4::Mp4File;
use lofty::mpeg::MpegFile;
use lofty::musepack::MpcFile;
use lofty::ogg::{OggPictureStorage, OpusFile, SpeexFile, VorbisFile};
use lofty::picture::{MimeType, Picture, PictureType};
use lofty::probe::Probe;
use lofty::properties::FileProperties;
use lofty::wavpack::WavPackFile;
use serde::{Deserialize, Serialize};

use crate::error::{CoreError, CoreResult};
use crate::text::{decode_base64, encode_base64};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Text {
    Title,
    Subtitle,
    Description,
    Comment,
    Performers,
    AlbumArtists,
    Composers,
    Conductor,
    Album,
    Genres,
    Grouping,
    Copyright,
    Lyrics,
    Directors,
    Producers,
    Writers,
    Publisher,
    EncodedBy,
    /// For whom it is suitable.
    AgeRating,
    Keywords,
    /// The series an episode is of.
    Show,
    Network,
}

impl Text {
    const ALL: [Self; 22] = [
        Self::Title,
        Self::Subtitle,
        Self::Description,
        Self::Comment,
        Self::Performers,
        Self::AlbumArtists,
        Self::Composers,
        Self::Conductor,
        Self::Album,
        Self::Genres,
        Self::Grouping,
        Self::Copyright,
        Self::Lyrics,
        Self::Directors,
        Self::Producers,
        Self::Writers,
        Self::Publisher,
        Self::EncodedBy,
        Self::AgeRating,
        Self::Keywords,
        Self::Show,
        Self::Network,
    ];

    /// Whether it is a list, of which each is written on its own.
    fn is_list(self) -> bool {
        matches!(
            self,
            Self::Performers
                | Self::AlbumArtists
                | Self::Composers
                | Self::Genres
                | Self::Directors
                | Self::Producers
                | Self::Writers
                | Self::Keywords
        )
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Number {
    Year,
    Track,
    TrackCount,
    Disc,
    DiscCount,
    Tempo,
    Season,
    Episode,
}

impl Number {
    const ALL: [Self; 8] = [
        Self::Year,
        Self::Track,
        Self::TrackCount,
        Self::Disc,
        Self::DiscCount,
        Self::Tempo,
        Self::Season,
        Self::Episode,
    ];
}

/// The tag of one format. A tag that cannot hold something has none of it, and ignores being given it.
trait Fields {
    fn text(&self, field: Text) -> Vec<String>;

    /// Replaces what is there. None of `values` is blank, and an empty list removes the field.
    fn set_text(&mut self, field: Text, values: &[String]);

    /// 0 when it is not there.
    fn number(&self, field: Number) -> u32;

    /// 0 removes it.
    fn set_number(&mut self, field: Number, value: u32);

    /// From 1 to 5 stars.
    fn rating(&self) -> Option<f64> {
        None
    }

    fn set_rating(&mut self, _stars: u8) {}

    fn pictures(&self) -> Vec<Picture> {
        Vec::new()
    }

    fn set_pictures(&mut self, _pictures: &[Picture]) {}

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError>;
}

/// `RATING` holds stars, or hundredths when it is more than 5.
fn stars_of(rating: &str) -> Option<f64> {
    let rating: f64 = rating.trim().parse().ok().filter(|r: &f64| *r > 0.0)?;
    let stars = if rating > 5.0 {
        (rating / 20.0).round_ties_even()
    } else {
        rating
    };
    Some(stars.clamp(1.0, 5.0))
}

/// The number and the count of `3/12`.
fn pair_of(text: &str) -> (u32, u32) {
    let mut parts = text.split(['/', '\0']).map(leading_number);
    (parts.next().unwrap_or(0), parts.next().unwrap_or(0))
}

/// The number some text starts with: the year of a date, or the part of a tempo before the point.
fn leading_number(text: &str) -> u32 {
    let text = text.trim();
    let end = text
        .find(|c: char| !c.is_ascii_digit())
        .unwrap_or(text.len());
    text[..end].parse().unwrap_or(0)
}

/// `3/12`, `3` or, without a number, `0/12`. None when there is neither.
fn pair_text(number: u32, count: u32) -> Option<String> {
    match (number, count) {
        (0, 0) => None,
        (number, 0) => Some(number.to_string()),
        (number, count) => Some(format!("{number}/{count}")),
    }
}

/// What a file is like, apart from its tags. 0 is not known.
#[derive(Debug, Default)]
struct Properties {
    duration_ms: u64,
    kbps: u32,
    width: u32,
    height: u32,
}

impl Properties {
    /// Works it out for a file with this many bytes of only sound.
    fn set_kbps(&mut self, length: u64) {
        let kbps = (length * 8).checked_div(self.duration_ms);
        self.kbps = kbps.and_then(|kbps| u32::try_from(kbps).ok()).unwrap_or(0);
    }
}

impl From<FileProperties> for Properties {
    fn from(properties: FileProperties) -> Self {
        let kbps = properties.audio_bitrate().or(properties.overall_bitrate());
        Self {
            duration_ms: u64::try_from(properties.duration().as_millis()).unwrap_or(u64::MAX),
            kbps: kbps.unwrap_or(0),
            ..Self::default()
        }
    }
}

struct Tag {
    fields: Box<dyn Fields>,
    is_changed: bool,
}

/// An open file with its tags, the one that counts most first.
struct Tagged {
    /// None for those that `lofty` does not know.
    kind: Option<FileType>,
    tags: Vec<Tag>,
    properties: Properties,
}

fn unsupported(path: &Path, why: &dyn std::fmt::Display) -> CoreError {
    CoreError::Unsupported(format!("{}: {why}", path.display()))
}

impl Tagged {
    /// Reads the tags. `is_new` makes the ones a file of its kind should have.
    fn read(path: &Path, file: &mut File, is_new: bool) -> CoreResult<Self> {
        if let Some(tagged) = Self::read_video(file, is_new).map_err(|e| unsupported(path, &e))? {
            return Ok(tagged);
        }
        file.rewind().map_err(|e| CoreError::io(path, e))?;
        let probe = Probe::new(BufReader::new(&*file));
        // By what is in the file, or else by its name.
        let kind = probe
            .guess_file_type()
            .map_err(|e| CoreError::io(path, e))?
            .file_type()
            .or_else(|| FileType::from_path(path))
            .ok_or_else(|| unsupported(path, &"not a known kind of file"))?;
        let tagged = file
            .rewind()
            .map_err(FileParseError::from)
            .and_then(|()| Self::read_kind(kind, &mut BufReader::new(file), is_new));
        match tagged {
            Ok(Some(tagged)) => Ok(tagged),
            Ok(None) => Err(unsupported(path, &"its tags cannot be edited")),
            Err(e) => Err(unsupported(path, &e)),
        }
    }

    /// Reads what is not only for sound. None when it is something else.
    fn read_video(file: &mut File, is_new: bool) -> std::io::Result<Option<Self>> {
        let mut start = Vec::new();
        file.rewind()?;
        (&mut *file).take(16).read_to_end(&mut start)?;
        let (tags, properties): (Vec<Box<dyn Fields>>, _) = if start.starts_with(&matroska::START) {
            let (tag, properties) = matroska::read(file)?;
            (vec![Box::new(tag)], properties)
        } else if start == asf::HEADER {
            let (tag, properties) = asf::read(file)?;
            (vec![Box::new(tag)], properties)
        } else if avi::is_avi(&start) {
            let (tag, information, properties) = avi::read(file, is_new)?;
            let mut tags: Vec<Box<dyn Fields>> = Vec::new();
            if let Some(tag) = tag {
                tags.push(Box::new(tag));
            }
            if let Some(information) = information {
                tags.push(Box::new(information));
            }
            (tags, properties)
        } else if let Some((tag, properties)) = theora::read(file)? {
            (vec![Box::new(tag)], properties)
        } else if let Some((tag, old, properties)) = program::read(file)? {
            let mut tags: Vec<Box<dyn Fields>> = vec![Box::new(tag)];
            if let Some(old) = old {
                tags.push(Box::new(old));
            }
            (tags, properties)
        } else {
            return Ok(None);
        };
        Ok(Some(Self::new(None, tags, properties)))
    }

    fn new(kind: Option<FileType>, tags: Vec<Box<dyn Fields>>, properties: Properties) -> Self {
        let tag = |fields| Tag {
            fields,
            is_changed: false,
        };
        Self {
            kind,
            tags: tags.into_iter().map(tag).collect(),
            properties,
        }
    }

    fn read_kind(
        kind: FileType,
        file: &mut BufReader<&mut File>,
        is_new: bool,
    ) -> Result<Option<Self>, FileParseError> {
        let options = ParseOptions::new();
        let mut tags: Vec<Option<Box<dyn Fields>>> = Vec::new();
        /// Adds a tag of the file, when it has one or should have one.
        macro_rules! add {
            ($tag:expr, $wrap:path) => {
                tags.push($tag.map(|tag| Box::new($wrap(tag)) as Box<dyn Fields>))
            };
            (new $tag:expr, $wrap:path) => {
                add!($tag.or_else(|| is_new.then(Default::default)), $wrap)
            };
        }
        let id3 = |tag: Option<lofty::id3::v2::Id3v2Tag>| {
            let tag = tag.map(id3::Id3::of);
            tag.or_else(|| is_new.then(id3::Id3::new))
        };
        // An ID3v2 tag in a format that is not meant to have one is left alone.
        let mut shown = Properties::default();
        let properties: FileProperties = match kind {
            FileType::Mpeg => {
                let mut f = MpegFile::read_from(file, options)?;
                add!(id3(f.remove_id3v2()), std::convert::identity);
                add!(f.remove_ape(), ape::Ape);
                add!(f.remove_id3v1(), small::Id3v1);
                (*f.properties()).into()
            }
            FileType::Aac => {
                let mut f = AacFile::read_from(file, options)?;
                add!(id3(f.remove_id3v2()), std::convert::identity);
                add!(f.remove_id3v1(), small::Id3v1);
                (*f.properties()).into()
            }
            FileType::Aiff => {
                let mut f = AiffFile::read_from(file, options)?;
                add!(id3(f.remove_id3v2()), std::convert::identity);
                f.properties().clone().into()
            }
            FileType::Wav => {
                let mut f = WavFile::read_from(file, options)?;
                add!(id3(f.remove_id3v2()), std::convert::identity);
                // The only one that many programs read.
                add!(new f.remove_riff_info(), small::Riff);
                (*f.properties()).into()
            }
            FileType::Flac => {
                let mut f = FlacFile::read_from(file, options)?;
                let pictures = f.remove_pictures();
                let mut tag = f.remove_vorbis_comments().unwrap_or_default();
                for (picture, information) in pictures {
                    // Only fails to work out what is given here.
                    let _ = tag.insert_picture(picture, Some(information));
                }
                add!(Some(tag), xiph::Xiph);
                (*f.properties()).into()
            }
            FileType::Vorbis => {
                let mut f = VorbisFile::read_from(file, options)?;
                add!(Some(std::mem::take(f.vorbis_comments_mut())), xiph::Xiph);
                (*f.properties()).into()
            }
            FileType::Opus => {
                let mut f = OpusFile::read_from(file, options)?;
                add!(Some(std::mem::take(f.vorbis_comments_mut())), xiph::Xiph);
                (*f.properties()).into()
            }
            FileType::Speex => {
                let mut f = SpeexFile::read_from(file, options)?;
                add!(Some(std::mem::take(f.vorbis_comments_mut())), xiph::Xiph);
                (*f.properties()).into()
            }
            FileType::Mp4 => {
                let (properties, has_sound) = movie::read(file.get_mut())?;
                shown = properties;
                file.rewind()?;
                // It fails for a film without sound, or with some that it does not know.
                let with_sound = has_sound.then(|| Mp4File::read_from(file, options).ok());
                let mut f = if let Some(f) = with_sound.flatten() {
                    f
                } else {
                    file.rewind()?;
                    let mut only_tags = options;
                    Mp4File::read_from(file, only_tags.read_properties(false))?
                };
                add!(new f.remove_ilst(), apple::Apple);
                f.properties().clone().into()
            }
            FileType::Ape => {
                let mut f = ApeFile::read_from(file, options)?;
                add!(new f.remove_ape(), ape::Ape);
                add!(f.remove_id3v1(), small::Id3v1);
                f.properties().clone().into()
            }
            FileType::WavPack => {
                let mut f = WavPackFile::read_from(file, options)?;
                add!(new f.remove_ape(), ape::Ape);
                add!(f.remove_id3v1(), small::Id3v1);
                (*f.properties()).into()
            }
            FileType::Mpc => {
                let mut f = MpcFile::read_from(file, options)?;
                add!(new f.remove_ape(), ape::Ape);
                add!(f.remove_id3v1(), small::Id3v1);
                f.properties().clone().into()
            }
            _ => return Ok(None),
        };
        let mut properties = Properties::from(properties);
        if properties.duration_ms == 0 {
            properties.duration_ms = shown.duration_ms;
        }
        (properties.width, properties.height) = (shown.width, shown.height);
        let tags = tags.into_iter().flatten().collect();
        Ok(Some(Self::new(Some(kind), tags, properties)))
    }

    fn text(&self, field: Text) -> Vec<String> {
        let all = self.tags.iter().map(|tag| filled(tag.fields.text(field)));
        all.into_iter().find(|v| !v.is_empty()).unwrap_or_default()
    }

    fn number(&self, field: Number) -> u32 {
        let mut all = self.tags.iter().map(|tag| tag.fields.number(field));
        all.find(|number| *number > 0).unwrap_or(0)
    }

    fn rating(&self) -> Option<f64> {
        self.tags.iter().find_map(|tag| tag.fields.rating())
    }

    fn pictures(&self) -> Vec<Picture> {
        let all = self.tags.iter().map(|tag| tag.fields.pictures());
        all.into_iter().find(|p| !p.is_empty()).unwrap_or_default()
    }

    /// What does not change is not written again, as it may be more than can be shown here: a date
    /// rather than a year, or a name with a comma in it.
    fn set_text(&mut self, field: Text, values: &[String]) {
        for tag in &mut self.tags {
            if filled(tag.fields.text(field)).join(BETWEEN) != values.join(BETWEEN) {
                tag.fields.set_text(field, values);
                tag.is_changed = true;
            }
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        for tag in &mut self.tags {
            if tag.fields.number(field) != value {
                tag.fields.set_number(field, value);
                tag.is_changed = true;
            }
        }
    }

    fn set_rating(&mut self, stars: u8) {
        let current = self
            .rating()
            .map_or(0, |stars| stars.round_ties_even() as u8);
        if current == stars {
            return;
        }
        for tag in &mut self.tags {
            tag.fields.set_rating(stars);
            tag.is_changed = true;
        }
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        for tag in &mut self.tags {
            tag.fields.set_pictures(pictures);
            tag.is_changed = true;
        }
    }

    fn save(&self, path: &Path, file: &mut File) -> CoreResult<()> {
        let mut changed = self.tags.iter().filter(|tag| tag.is_changed).peekable();
        if changed.peek().is_some() && matches!(self.kind, Some(FileType::Wav | FileType::Aiff)) {
            chunks::mend_size(file).map_err(|e| CoreError::io(path, e))?;
        }
        for tag in changed {
            file.rewind().map_err(|e| CoreError::io(path, e))?;
            tag.fields
                .save(file, WriteOptions::new())
                .map_err(|e| CoreError::Metadata(format!("{}: {e}", path.display())))?;
        }
        Ok(())
    }
}

const BETWEEN: &str = "; ";

fn filled(values: Vec<String>) -> Vec<String> {
    let mut values = values;
    values.retain(|value| !value.trim().is_empty());
    values
}

/// Opens a file, waiting a little for a program that is just done with it, such as the player.
fn open(path: &Path, for_writing: bool) -> CoreResult<File> {
    const TRIES: usize = 5;
    const PAUSE: Duration = Duration::from_millis(80);
    if !path.is_file() {
        return Err(CoreError::NotFound(path.to_path_buf()));
    }
    let mut options = OpenOptions::new();
    options.read(true).write(for_writing);
    let mut result = options.open(path);
    for _ in 1..TRIES {
        if result.is_ok() {
            break;
        }
        std::thread::sleep(PAUSE);
        result = options.open(path);
    }
    result.map_err(|e| CoreError::io(path, e))
}

/// What the properties window shows. Lists are joined with `; `, and numbers are 0 when absent.
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Details {
    pub title: String,
    pub subtitle: String,
    pub artist: String,
    pub album: String,
    pub album_artist: String,
    pub composers: String,
    pub conductor: String,
    pub genres: String,
    pub grouping: String,
    pub copyright: String,
    pub comment: String,
    pub lyrics: String,
    pub description: String,
    pub directors: String,
    pub producers: String,
    pub writers: String,
    pub publisher: String,
    pub encoded_by: String,
    pub age_rating: String,
    pub keywords: String,
    pub show: String,
    pub network: String,
    pub season: u32,
    pub episode: u32,
    pub year: u32,
    pub track: u32,
    pub track_count: u32,
    pub disc: u32,
    pub disc_count: u32,
    pub beats_per_minute: u32,
    /// From 1 to 5 stars.
    pub rating: Option<f64>,
    /// The front cover, or else the first picture, in base64.
    pub artwork: Option<String>,
    pub duration_ms: u64,
    pub kbps: u32,
    /// The size of the picture of a video.
    pub width: u32,
    pub height: u32,
}

/// Reads what the properties window shows of a file.
///
/// # Errors
/// [`CoreError::Unsupported`] for a file whose tags are not known here.
pub fn read(path: &Path) -> CoreResult<Details> {
    details_of(path, true)
}

fn details_of(path: &Path, with_artwork: bool) -> CoreResult<Details> {
    let tagged = Tagged::read(path, &mut open(path, false)?, false)?;
    let text = |field| tagged.text(field).join(BETWEEN);
    let number = |field| tagged.number(field);
    let pictures = if with_artwork {
        tagged.pictures()
    } else {
        Vec::new()
    };
    let artwork = pictures
        .iter()
        .find(|p| p.pic_type() == PictureType::CoverFront && !p.data().is_empty())
        .or_else(|| pictures.iter().find(|p| !p.data().is_empty()));
    let properties = &tagged.properties;
    Ok(Details {
        title: text(Text::Title),
        subtitle: text(Text::Subtitle),
        artist: text(Text::Performers),
        album: text(Text::Album),
        album_artist: text(Text::AlbumArtists),
        composers: text(Text::Composers),
        conductor: text(Text::Conductor),
        genres: text(Text::Genres),
        grouping: text(Text::Grouping),
        copyright: text(Text::Copyright),
        comment: text(Text::Comment),
        lyrics: text(Text::Lyrics),
        description: text(Text::Description),
        directors: text(Text::Directors),
        producers: text(Text::Producers),
        writers: text(Text::Writers),
        publisher: text(Text::Publisher),
        encoded_by: text(Text::EncodedBy),
        age_rating: text(Text::AgeRating),
        keywords: text(Text::Keywords),
        show: text(Text::Show),
        network: text(Text::Network),
        season: number(Number::Season),
        episode: number(Number::Episode),
        year: number(Number::Year),
        track: number(Number::Track),
        track_count: number(Number::TrackCount),
        disc: number(Number::Disc),
        disc_count: number(Number::DiscCount),
        beats_per_minute: number(Number::Tempo),
        rating: tagged.rating(),
        artwork: artwork.map(|picture| encode_base64(picture.data())),
        duration_ms: properties.duration_ms,
        kbps: properties.kbps,
        width: properties.width,
        height: properties.height,
    })
}

/// What to change, as the user typed it. What is absent stays, and what is empty is removed.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Edit {
    pub title: Option<String>,
    pub subtitle: Option<String>,
    pub artist: Option<String>,
    pub album: Option<String>,
    pub album_artist: Option<String>,
    pub composers: Option<String>,
    pub conductor: Option<String>,
    pub genres: Option<String>,
    pub grouping: Option<String>,
    pub copyright: Option<String>,
    pub comment: Option<String>,
    pub lyrics: Option<String>,
    pub description: Option<String>,
    pub directors: Option<String>,
    pub producers: Option<String>,
    pub writers: Option<String>,
    pub publisher: Option<String>,
    pub encoded_by: Option<String>,
    pub age_rating: Option<String>,
    pub keywords: Option<String>,
    pub show: Option<String>,
    pub network: Option<String>,
    pub season: Option<String>,
    pub episode: Option<String>,
    pub year: Option<String>,
    pub track: Option<String>,
    pub track_count: Option<String>,
    pub disc: Option<String>,
    pub disc_count: Option<String>,
    pub beats_per_minute: Option<String>,
    /// Stars, of which less than half a one is none.
    pub rating: Option<f64>,
    /// The front cover in base64, which replaces every picture.
    pub artwork: Option<String>,
}

/// The parts of a list the user typed, which are separated by `;`, or else by `,`. A name with a
/// comma in it is therefore kept whole with a `;` after it.
fn split(list: &str) -> Vec<String> {
    let between = if list.contains(';') { ';' } else { ',' };
    let parts = list.split(between).map(str::trim);
    parts
        .filter(|part| !part.is_empty())
        .map(str::to_owned)
        .collect()
}

/// Writes an edit into a file.
///
/// # Errors
/// [`CoreError::Unsupported`], with the file as it was, when its tags are not known here.
pub fn write(path: &Path, edit: &Edit) -> CoreResult<()> {
    change(path, &mut open(path, true)?, edit)
}

fn change(path: &Path, file: &mut File, edit: &Edit) -> CoreResult<()> {
    let cover = match &edit.artwork {
        Some(artwork) => Some(cover_of(artwork)?),
        None => None,
    };
    let mut tagged = Tagged::read(path, file, true)?;
    let texts = [
        (Text::Title, &edit.title),
        (Text::Subtitle, &edit.subtitle),
        (Text::Performers, &edit.artist),
        (Text::Album, &edit.album),
        (Text::AlbumArtists, &edit.album_artist),
        (Text::Composers, &edit.composers),
        (Text::Conductor, &edit.conductor),
        (Text::Genres, &edit.genres),
        (Text::Grouping, &edit.grouping),
        (Text::Copyright, &edit.copyright),
        (Text::Comment, &edit.comment),
        (Text::Lyrics, &edit.lyrics),
        (Text::Description, &edit.description),
        (Text::Directors, &edit.directors),
        (Text::Producers, &edit.producers),
        (Text::Writers, &edit.writers),
        (Text::Publisher, &edit.publisher),
        (Text::EncodedBy, &edit.encoded_by),
        (Text::AgeRating, &edit.age_rating),
        (Text::Keywords, &edit.keywords),
        (Text::Show, &edit.show),
        (Text::Network, &edit.network),
    ];
    for (field, value) in texts {
        let Some(value) = value else { continue };
        if tagged.text(field).join(BETWEEN) == *value && !value.trim().is_empty() {
            continue;
        }
        let values = if field.is_list() {
            split(value)
        } else {
            filled(vec![value.clone()])
        };
        tagged.set_text(field, &values);
    }
    let numbers = [
        (Number::Year, &edit.year),
        (Number::Track, &edit.track),
        (Number::TrackCount, &edit.track_count),
        (Number::Disc, &edit.disc),
        (Number::DiscCount, &edit.disc_count),
        (Number::Tempo, &edit.beats_per_minute),
        (Number::Season, &edit.season),
        (Number::Episode, &edit.episode),
    ];
    for (field, value) in numbers {
        if let Some(value) = value {
            tagged.set_number(field, value.trim().parse().unwrap_or(0));
        }
    }
    if let Some(rating) = edit.rating {
        tagged.set_rating(whole_stars(rating));
    }
    if let Some(cover) = cover {
        tagged.set_pictures(&cover);
    }
    tagged.save(path, file)
}

fn whole_stars(rating: f64) -> u8 {
    if rating >= 0.5 {
        rating.round_ties_even().clamp(1.0, 5.0) as u8
    } else {
        0
    }
}

fn cover_of(base64: &str) -> CoreResult<Vec<Picture>> {
    let data = decode_base64(base64)
        .ok_or_else(|| CoreError::InvalidArgument("the artwork is not base64".to_owned()))?;
    if data.is_empty() {
        return Ok(Vec::new());
    }
    let kind = match data[..] {
        [0xFF, 0xD8, ..] => MimeType::Jpeg,
        [b'G', b'I', b'F', ..] => MimeType::Gif,
        [b'B', b'M', ..] => MimeType::Bmp,
        _ => MimeType::Png,
    };
    let picture = Picture::unchecked(data)
        .mime_type(kind)
        .pic_type(PictureType::CoverFront)
        .build();
    Ok(vec![picture])
}

/// Copies the metadata of one file to another, which may be of another format. Lyrics,
/// pictures and the rating of the other stay when the first has none.
///
/// # Errors
/// [`CoreError::Unsupported`], with the file as it was, when the tags of either are not known here.
pub fn copy(source: &Path, destination: &Path) -> CoreResult<()> {
    let source = Tagged::read(source, &mut open(source, false)?, false)?;
    let mut file = open(destination, true)?;
    let mut tagged = Tagged::read(destination, &mut file, true)?;
    for field in Text::ALL {
        let values = source.text(field);
        if field != Text::Lyrics || !values.is_empty() {
            tagged.set_text(field, &values);
        }
    }
    for field in Number::ALL {
        tagged.set_number(field, source.number(field));
    }
    if let Some(rating) = source.rating() {
        tagged.set_rating(whole_stars(rating));
    }
    let pictures = source.pictures();
    if !pictures.is_empty() {
        tagged.set_pictures(&pictures);
    }
    tagged.save(destination, &mut file)
}

#[cfg(test)]
mod tests;
