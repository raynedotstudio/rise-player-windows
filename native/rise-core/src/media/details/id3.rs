//! ID3v2, the tag of MP3 files, and of WAV and AIFF files in a chunk.

use std::borrow::Cow;
use std::fs::File;
use std::io::Cursor;

use lofty::config::{ParseOptions, WriteOptions};
use lofty::error::{FileEncodingError, TagEncodingError};
use lofty::file::AudioFile;
use lofty::id3::v2::{
    AttachedPictureFrame, CommentFrame, Frame, FrameId, Id3v2Tag, Id3v2Version, PopularimeterFrame,
    TextInformationFrame, TimestampFrame, UnsynchronizedTextFrame,
};
use lofty::mpeg::MpegFile;
use lofty::picture::Picture;
use lofty::tag::items::Timestamp;
use lofty::tag::TagExt;
use lofty::TextEncoding;

use super::{leading_number, pair_of, pair_text, Fields, Number, Text, BETWEEN};

/// Whose ratings are written. The rating of a file is one of each program's.
const PLAYER: &str = "Windows Media Player 9 Series";
/// Of a comment and of lyrics, which have to have one.
const LANGUAGE: [u8; 3] = *b"eng";
/// What iTunes keeps for itself in comments.
const ITUNES: &str = "iTun";

/// What an older tag cannot hold. A tag with one of these becomes a newer one, to keep it.
const ONLY_IN_V4: [&str; 14] = [
    "ASPI", "EQU2", "RVA2", "SEEK", "SIGN", "TDEN", "TDRL", "TDTG", "TMOO", "TPRO", "TSOA", "TSOP",
    "TSOT", "TSST",
];
/// The names of people, which older tags separate with a slash.
const PEOPLE: [&str; 5] = ["TPE1", "TPE2", "TPE3", "TPE4", "TCOM"];

pub(super) struct Id3 {
    tag: Id3v2Tag,
    /// Whether it is version 2.4 rather than an older one.
    is_v4: bool,
}

fn name(field: Text) -> Option<&'static str> {
    match field {
        Text::Title => Some("TIT2"),
        Text::Subtitle => Some("TIT3"),
        Text::Performers => Some("TPE1"),
        Text::AlbumArtists => Some("TPE2"),
        Text::Composers => Some("TCOM"),
        Text::Conductor => Some("TPE3"),
        Text::Album => Some("TALB"),
        Text::Genres => Some("TCON"),
        Text::Grouping => Some("TIT1"),
        Text::Copyright => Some("TCOP"),
        Text::Writers => Some("TEXT"),
        Text::Publisher => Some("TPUB"),
        Text::EncodedBy => Some("TENC"),
        _ => None,
    }
}

/// What has no frame of its own is a text with this description.
fn user_name(field: Text) -> Option<&'static str> {
    match field {
        Text::Description => Some("Description"),
        Text::Directors => Some("DIRECTOR"),
        Text::Producers => Some("PRODUCER"),
        Text::AgeRating => Some("CONTENTRATING"),
        Text::Keywords => Some("KEYWORDS"),
        Text::Show => Some("SHOW"),
        Text::Network => Some("NETWORK"),
        _ => None,
    }
}

fn user_number(field: Number) -> Option<&'static str> {
    match field {
        Number::Season => Some("SEASON"),
        Number::Episode => Some("EPISODE"),
        _ => None,
    }
}

fn number_name(field: Number) -> &'static str {
    match field {
        Number::Year => "TDRC",
        Number::Track | Number::TrackCount => "TRCK",
        Number::Disc | Number::DiscCount => "TPOS",
        Number::Tempo => "TBPM",
        // They are texts of their own. See `user_number`.
        Number::Season | Number::Episode => "",
    }
}

fn id(name: &'static str) -> FrameId<'static> {
    FrameId::Valid(Cow::Borrowed(name))
}

/// The description and text of a comment.
fn comment_of<'a>(frame: &'a Frame<'_>) -> Option<(&'a str, &'a str)> {
    match frame {
        Frame::Comment(frame) => Some((&frame.description, &frame.content)),
        _ => None,
    }
}

/// The description and text of lyrics.
fn lyrics_of<'a>(frame: &'a Frame<'_>) -> Option<(&'a str, &'a str)> {
    match frame {
        Frame::UnsynchronizedText(frame) => Some((&frame.description, &frame.content)),
        _ => None,
    }
}

type Described = for<'a> fn(&'a Frame<'_>) -> Option<(&'a str, &'a str)>;

impl Id3 {
    pub fn of(tag: Id3v2Tag) -> Self {
        let is_v4 = tag.original_version() == Id3v2Version::V4;
        Self { tag, is_v4 }
    }

    /// An empty tag, of the version that every program can read.
    pub fn new() -> Self {
        Self {
            tag: Id3v2Tag::new(),
            is_v4: false,
        }
    }

    /// Reads a tag that is not at the start of a file.
    pub fn parse(data: &[u8]) -> Option<Self> {
        let options = ParseOptions::new().read_properties(false);
        let mut file = MpegFile::read_from(&mut Cursor::new(data), options).ok()?;
        file.remove_id3v2().map(Self::of)
    }

    /// The whole tag as it is in a file. Nothing when it is empty.
    pub fn data(&self, options: WriteOptions) -> Result<Vec<u8>, TagEncodingError> {
        let mut data = Vec::new();
        if !self.tag.is_empty() {
            let options = self.options(options).preferred_padding(0);
            self.tag.dump_to(&mut data, options)?;
        }
        Ok(data)
    }

    fn options(&self, mut options: WriteOptions) -> WriteOptions {
        let mut frames = (&self.tag).into_iter();
        let needs_v4 = frames.any(|frame| ONLY_IN_V4.contains(&frame.id_str()));
        options.use_id3v23(!self.is_v4 && !needs_v4)
    }

    fn values(&self, name: &'static str) -> Vec<String> {
        let Some(text) = self.tag.get_text(&id(name)) else {
            return Vec::new();
        };
        let is_split = |c| c == '\0' || c == '/' && !self.is_v4 && PEOPLE.contains(&name);
        text.split(is_split).map(str::to_owned).collect()
    }

    fn set(&mut self, name: &'static str, value: Option<String>) {
        self.tag.remove(&id(name)).for_each(drop);
        if let Some(value) = value {
            let frame = TextInformationFrame::new(id(name), TextEncoding::UTF8, value);
            self.tag.insert(Frame::Text(frame));
        }
    }

    fn set_user(&mut self, name: &str, value: Option<String>) {
        self.tag.remove_user_text(name);
        if let Some(value) = value {
            self.tag.insert_user_text(name.to_owned(), value);
        }
    }

    fn pair(&self, name: &'static str) -> (u32, u32) {
        self.tag.get_text(&id(name)).map_or((0, 0), pair_of)
    }

    /// The one without a description, or else any that is not iTunes's own.
    fn described(&self, read: Described) -> Option<(&str, &str)> {
        let all = || (&self.tag).into_iter().filter_map(read);
        let plain = all().find(|(description, _)| description.is_empty());
        plain.or_else(|| all().find(|(description, _)| !description.starts_with(ITUNES)))
    }

    /// Puts a frame in the place of what [`Self::described`] finds. Others stay.
    fn replace_described(&mut self, read: Described, frame: Option<Frame<'static>>) {
        let current = self.described(read).map(|(d, _)| d.to_owned());
        let current = current.unwrap_or_default();
        self.tag
            .retain(|frame| !read(frame).is_some_and(|(d, _)| d == current));
        if let Some(frame) = frame {
            self.tag.insert(frame);
        }
    }
}

impl Fields for Id3 {
    fn text(&self, field: Text) -> Vec<String> {
        let one = |text: Option<&str>| text.map(str::to_owned).into_iter().collect();
        match field {
            Text::Genres => {
                let genres = self.tag.genres().into_iter().flatten();
                let parts = genres.flat_map(|genre| genre.split(';'));
                parts.map(|part| part.trim().to_owned()).collect()
            }
            Text::Comment => one(self.described(comment_of).map(|(_, text)| text)),
            Text::Lyrics => one(self.described(lyrics_of).map(|(_, text)| text)),
            _ => match (name(field), user_name(field)) {
                (Some(name), _) => self.values(name),
                (None, Some(name)) => {
                    let text = self.tag.get_user_text(name).unwrap_or_default();
                    text.split(['\0', ';'])
                        .filter(|part| !part.trim().is_empty())
                        .map(|part| part.trim().to_owned())
                        .collect()
                }
                (None, None) => Vec::new(),
            },
        }
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        let between = match field {
            _ if self.is_v4 => "\0",
            Text::Genres => ";",
            _ => "/",
        };
        let value = (!values.is_empty()).then(|| values.join(between));
        let encoding = TextEncoding::UTF8;
        match field {
            Text::Comment => {
                let frame = value.map(|v| CommentFrame::new(encoding, LANGUAGE, "", v));
                self.replace_described(comment_of, frame.map(Frame::Comment));
            }
            Text::Lyrics => {
                let frame = value.map(|v| UnsynchronizedTextFrame::new(encoding, LANGUAGE, "", v));
                self.replace_described(lyrics_of, frame.map(Frame::UnsynchronizedText));
            }
            _ => {
                if let Some(name) = name(field) {
                    self.set(name, value);
                } else if let Some(name) = user_name(field) {
                    self.set_user(name, (!values.is_empty()).then(|| values.join(BETWEEN)));
                }
            }
        }
    }

    fn number(&self, field: Number) -> u32 {
        if let Some(name) = user_number(field) {
            return self.tag.get_user_text(name).map_or(0, leading_number);
        }
        let name = number_name(field);
        match field {
            Number::Year => match self.tag.get(&id(name)) {
                Some(Frame::Timestamp(frame)) => frame.timestamp.year.into(),
                _ => self.tag.get_text(&id(name)).map_or(0, leading_number),
            },
            Number::Track | Number::Disc => self.pair(name).0,
            Number::TrackCount | Number::DiscCount => self.pair(name).1,
            Number::Tempo => {
                let tempo = self
                    .tag
                    .get_text(&id(name))
                    .and_then(|t| t.trim().parse().ok());
                tempo.map_or(0, |tempo: f64| tempo.round_ties_even() as u32)
            }
            Number::Season | Number::Episode => 0,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        if let Some(name) = user_number(field) {
            self.set_user(name, (value > 0).then(|| value.to_string()));
            return;
        }
        let name = number_name(field);
        let (number, count) = self.pair(name);
        let text = match field {
            Number::Year => {
                self.tag.remove(&id(name)).for_each(drop);
                if let Some(year) = u16::try_from(value).ok().filter(|y| (1..=9999).contains(y)) {
                    let date = Timestamp {
                        year,
                        ..Timestamp::default()
                    };
                    let frame = TimestampFrame::new(id(name), TextEncoding::Latin1, date);
                    self.tag.insert(Frame::Timestamp(frame));
                }
                return;
            }
            Number::Track | Number::Disc => pair_text(value, count),
            Number::TrackCount | Number::DiscCount => pair_text(number, value),
            Number::Tempo | Number::Season | Number::Episode => {
                (value > 0).then(|| value.to_string())
            }
        };
        self.set(name, text);
    }

    fn rating(&self) -> Option<f64> {
        let all = || {
            (&self.tag).into_iter().filter_map(|frame| match frame {
                Frame::Popularimeter(frame) => Some(frame),
                _ => None,
            })
        };
        let own = all().find(|frame| frame.email == PLAYER);
        match own.or_else(|| all().next())?.rating {
            0 => None,
            1..=31 => Some(1.0),
            32..=95 => Some(2.0),
            96..=159 => Some(3.0),
            160..=223 => Some(4.0),
            224..=255 => Some(5.0),
        }
    }

    fn set_rating(&mut self, stars: u8) {
        let rating = match stars {
            0 => 0,
            1 => 1,
            2 => 64,
            3 => 128,
            4 => 196,
            _ => 255,
        };
        // How often it was played is kept.
        let mut counter = 0;
        self.tag.retain(|frame| match frame {
            Frame::Popularimeter(frame) if frame.email == PLAYER => {
                counter = frame.counter;
                false
            }
            _ => true,
        });
        if rating > 0 || (&self.tag).into_iter().any(is_rating) || counter > 0 {
            let frame = PopularimeterFrame::new(PLAYER, rating, counter);
            self.tag.insert(Frame::Popularimeter(frame));
        }
    }

    fn pictures(&self) -> Vec<Picture> {
        let frames = (&self.tag).into_iter();
        frames
            .filter_map(|frame| match frame {
                Frame::Picture(frame) => Some(frame.picture.clone().into_owned()),
                _ => None,
            })
            .collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.tag.retain(|frame| !matches!(frame, Frame::Picture(_)));
        for picture in pictures {
            let frame = AttachedPictureFrame::new(TextEncoding::UTF8, picture.clone());
            self.tag.insert(Frame::Picture(frame));
        }
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        self.tag.save_to(file, self.options(options))
    }
}

fn is_rating(frame: &Frame<'_>) -> bool {
    matches!(frame, Frame::Popularimeter(_))
}
