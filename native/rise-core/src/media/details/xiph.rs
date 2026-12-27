//! The comments of FLAC, Ogg Vorbis, Opus and Speex files.

use std::fs::File;

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::ogg::tag::VorbisComments;
use lofty::ogg::OggPictureStorage;
use lofty::picture::Picture;
use lofty::tag::TagExt;

use super::{leading_number, pair_of, stars_of, Fields, Number, Text};

const RATING: &str = "RATING";

pub(super) struct Xiph(pub VorbisComments);

/// The names of a field. The first is what is written, and the others are read when it is absent.
fn names(field: Text) -> &'static [&'static str] {
    match field {
        Text::Title => &["TITLE"],
        Text::Subtitle => &["SUBTITLE"],
        Text::Description => &["DESCRIPTION"],
        Text::Comment => &["COMMENT", "DESCRIPTION"],
        Text::Performers => &["ARTIST"],
        Text::AlbumArtists => &["ALBUMARTIST", "ALBUM ARTIST", "ENSEMBLE"],
        Text::Composers => &["COMPOSER"],
        Text::Conductor => &["CONDUCTOR"],
        Text::Album => &["ALBUM"],
        Text::Genres => &["GENRE"],
        Text::Grouping => &["GROUPING"],
        Text::Copyright => &["COPYRIGHT"],
        Text::Lyrics => &["LYRICS", "UNSYNCEDLYRICS"],
        Text::Directors => &["DIRECTOR"],
        Text::Producers => &["PRODUCER"],
        Text::Writers => &["WRITER"],
        Text::Publisher => &["PUBLISHER", "ORGANIZATION", "LABEL"],
        Text::EncodedBy => &["ENCODED-BY", "ENCODEDBY"],
        Text::AgeRating => &["CONTENTRATING"],
        Text::Keywords => &["KEYWORDS"],
        Text::Show => &["SHOW"],
        Text::Network => &["NETWORK"],
    }
}

fn number_names(field: Number) -> &'static [&'static str] {
    match field {
        Number::Year => &["DATE", "YEAR"],
        Number::Track => &["TRACKNUMBER"],
        Number::TrackCount => &["TRACKTOTAL", "TOTALTRACKS"],
        Number::Disc => &["DISCNUMBER"],
        Number::DiscCount => &["DISCTOTAL", "TOTALDISCS"],
        Number::Tempo => &["TEMPO", "BPM"],
        Number::Season => &["SEASON", "SEASON_NUMBER"],
        Number::Episode => &["EPISODE", "EPISODE_SORT"],
    }
}

impl Xiph {
    fn first(&self, names: &[&str]) -> Vec<String> {
        let all = names.iter().map(|name| self.0.get_all(name));
        all.map(|values| values.map(str::to_owned).collect::<Vec<_>>())
            .find(|values| values.iter().any(|value| !value.trim().is_empty()))
            .unwrap_or_default()
    }

    /// Replaces every name of a field with its first.
    fn replace(&mut self, names: &[&str], values: impl IntoIterator<Item = String>) {
        for name in names {
            self.0.remove(name).for_each(drop);
        }
        for value in values {
            self.0.push(names[0].to_owned(), value);
        }
    }
}

impl Fields for Xiph {
    fn text(&self, field: Text) -> Vec<String> {
        self.first(names(field))
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        // A description is a field of its own, but for one that stands in for a missing comment.
        let has_comment = self.0.get(names(Text::Comment)[0]).is_some();
        let names = match field {
            Text::Comment if has_comment || !values.is_empty() => &names(field)[..1],
            _ => names(field),
        };
        self.replace(names, values.iter().cloned());
    }

    fn number(&self, field: Number) -> u32 {
        let text = self.first(number_names(field)).into_iter().next();
        let number = text.as_deref().map_or(0, leading_number);
        // Some write both numbers as one, such as 3/12.
        let whole = match field {
            Number::TrackCount if number == 0 => "TRACKNUMBER",
            Number::DiscCount if number == 0 => "DISCNUMBER",
            _ => return number,
        };
        self.0.get(whole).map_or(0, |text| pair_of(text).1)
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let numbers = [
            (Number::Track, Number::TrackCount),
            (Number::Disc, Number::DiscCount),
        ];
        for (number, count) in numbers {
            let has_both = self.0.get(number_names(number)[0]);
            if (field == number || field == count) && has_both.is_some_and(|t| t.contains('/')) {
                // Takes the two apart, so that one can change.
                let (first, second) = (self.number(number), self.number(count));
                self.replace(number_names(number), Some(first.to_string()));
                self.replace(number_names(count), Some(second.to_string()));
            }
        }
        let value = (value > 0).then(|| value.to_string());
        self.replace(number_names(field), value);
    }

    fn rating(&self) -> Option<f64> {
        self.0.get(RATING).and_then(stars_of)
    }

    fn set_rating(&mut self, stars: u8) {
        let hundredths = (stars > 0).then(|| (u32::from(stars) * 20).to_string());
        self.replace(&[RATING], hundredths);
    }

    fn pictures(&self) -> Vec<Picture> {
        let pictures = self.0.pictures().iter();
        pictures.map(|(picture, _)| picture.clone()).collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.0.remove_pictures();
        for picture in pictures {
            // Its size in pixels may not be known, which only leaves it out.
            let information = lofty::picture::PictureInformation::from_picture(picture);
            let information = information.unwrap_or_default();
            let _ = self.0.insert_picture(picture.clone(), Some(information));
        }
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        self.0.save_to(file, options)
    }
}
