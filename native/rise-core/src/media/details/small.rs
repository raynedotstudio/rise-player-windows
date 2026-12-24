//! Tags that hold little and stand beside a fuller one: ID3v1, and the list of information in WAV
//! files.

use std::fs::File;

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::id3::v1::{Id3v1Tag, GENRES};
use lofty::iff::wav::RiffInfoList;
use lofty::tag::TagExt;

use super::{leading_number, Fields, Number, Text, BETWEEN};

pub(super) struct Id3v1(pub Id3v1Tag);

impl Id3v1 {
    fn place(&mut self, field: Text) -> Option<&mut Option<String>> {
        match field {
            Text::Title => Some(&mut self.0.title),
            Text::Performers => Some(&mut self.0.artist),
            Text::Album => Some(&mut self.0.album),
            Text::Comment => Some(&mut self.0.comment),
            _ => None,
        }
    }
}

impl Fields for Id3v1 {
    fn text(&self, field: Text) -> Vec<String> {
        let text = match field {
            Text::Title => self.0.title.clone(),
            Text::Performers => self.0.artist.clone(),
            Text::Album => self.0.album.clone(),
            Text::Comment => self.0.comment.clone(),
            Text::Genres => {
                let genre = self
                    .0
                    .genre
                    .and_then(|genre| GENRES.get(usize::from(genre)));
                genre.map(|genre| (*genre).to_owned())
            }
            _ => None,
        };
        text.into_iter().collect()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        if field == Text::Genres {
            let place = |name: &String| GENRES.iter().position(|g| g.eq_ignore_ascii_case(name));
            let genre = values.first().and_then(place);
            self.0.genre = genre.and_then(|genre| u8::try_from(genre).ok());
        } else if let Some(place) = self.place(field) {
            // What is longer than it can hold is cut off when it is saved.
            *place = (!values.is_empty()).then(|| values.join(BETWEEN));
        }
    }

    fn number(&self, field: Number) -> u32 {
        match field {
            Number::Year => self.0.year.unwrap_or(0).into(),
            Number::Track => self.0.track_number.unwrap_or(0).into(),
            _ => 0,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        match field {
            Number::Year => self.0.year = u16::try_from(value).ok().filter(|y| *y > 0),
            Number::Track => self.0.track_number = u8::try_from(value).ok().filter(|t| *t > 0),
            _ => {}
        }
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        self.0.save_to(file, options)
    }
}

pub(super) struct Riff(pub RiffInfoList);

fn name(field: Text) -> Option<&'static str> {
    match field {
        Text::Title => Some("INAM"),
        Text::Performers => Some("IART"),
        Text::Composers => Some("IMUS"),
        Text::Album => Some("IPRD"),
        Text::Genres => Some("IGNR"),
        Text::Copyright => Some("ICOP"),
        Text::Comment => Some("ICMT"),
        _ => None,
    }
}

fn number_name(field: Number) -> Option<&'static str> {
    match field {
        Number::Year => Some("ICRD"),
        Number::Track => Some("ITRK"),
        Number::TrackCount => Some("IFRM"),
        _ => None,
    }
}

impl Riff {
    fn set(&mut self, name: Option<&'static str>, value: Option<String>) {
        let Some(name) = name else { return };
        self.0.remove(name);
        if let Some(value) = value {
            self.0.insert(name.to_owned(), value);
        }
    }
}

impl Fields for Riff {
    fn text(&self, field: Text) -> Vec<String> {
        let text = name(field).and_then(|name| self.0.get(name));
        text.map(str::to_owned).into_iter().collect()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        let value = (!values.is_empty()).then(|| values.join(BETWEEN));
        self.set(name(field), value);
    }

    fn number(&self, field: Number) -> u32 {
        let get = |name| self.0.get(name);
        let text = number_name(field).and_then(get);
        let text = text.or_else(|| get("IPRT").filter(|_| field == Number::Track));
        text.map_or(0, leading_number)
    }

    fn set_number(&mut self, field: Number, value: u32) {
        if field == Number::Track {
            self.0.remove("IPRT");
        }
        let value = (value > 0).then(|| value.to_string());
        self.set(number_name(field), value);
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        self.0.save_to(file, options)
    }
}
