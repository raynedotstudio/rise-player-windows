//! The metadata of MP4 files, which iTunes defined.

use std::borrow::Cow;
use std::fs::File;
use std::io::Seek;

use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::mp4::{Atom, AtomData, AtomIdent, DataType, Ilst};
use lofty::picture::Picture;
use lofty::tag::TagExt;

use super::room::length_of;
use super::{leading_number, movie, stars_of, Fields, Number, Text, BETWEEN};

/// A larger file is not written again whole.
const SMALL: u64 = 64 << 20;

const TEMPO: AtomIdent<'static> = AtomIdent::Fourcc(*b"tmpo");
const SEASON: AtomIdent<'static> = AtomIdent::Fourcc(*b"tvsn");
const EPISODE: AtomIdent<'static> = AtomIdent::Fourcc(*b"tves");
const YEAR: AtomIdent<'static> = AtomIdent::Fourcc(*b"\xA9day");
const TRACK: AtomIdent<'static> = AtomIdent::Fourcc(*b"trkn");
const DISC: AtomIdent<'static> = AtomIdent::Fourcc(*b"disk");

pub(super) struct Apple(pub Ilst);

fn name(field: Text) -> AtomIdent<'static> {
    AtomIdent::Fourcc(*match field {
        Text::Title => b"\xA9nam",
        Text::Subtitle => b"Subt",
        Text::Description => b"desc",
        Text::Comment => b"\xA9cmt",
        Text::Performers => b"\xA9ART",
        Text::AlbumArtists => b"aART",
        Text::Composers => b"\xA9wrt",
        Text::Conductor => b"cond",
        Text::Album => b"\xA9alb",
        Text::Genres => b"\xA9gen",
        Text::Grouping => b"\xA9grp",
        Text::Copyright => b"cprt",
        Text::Lyrics => b"\xA9lyr",
        Text::EncodedBy => b"\xA9enc",
        Text::Publisher => b"\xA9pub",
        Text::Keywords => b"keyw",
        Text::Show => b"tvsh",
        Text::Network => b"tvnn",
        Text::Directors => return named("DIRECTOR"),
        Text::Producers => return named("PRODUCER"),
        Text::Writers => return named("WRITER"),
        Text::AgeRating => return named("CONTENTRATING"),
    })
}

/// A field that iTunes does not have, by the name other programs give it.
fn named(name: &'static str) -> AtomIdent<'static> {
    AtomIdent::Freeform {
        mean: Cow::Borrowed("com.apple.iTunes"),
        name: Cow::Borrowed(name),
    }
}

/// iTunes keeps the system, the rating and a number: `mpaa|PG-13|300|`.
const ITUNES_RATING: &str = "iTunEXTC";

/// The name some programs use where this one uses another.
fn other_name(field: Text) -> Option<AtomIdent<'static>> {
    match field {
        Text::Subtitle => Some(named("SUBTITLE")),
        Text::Conductor => Some(named("CONDUCTOR")),
        Text::Publisher => Some(named("PUBLISHER")),
        Text::Writers => Some(named("SCREENWRITER")),
        Text::AgeRating => Some(named(ITUNES_RATING)),
        _ => None,
    }
}

impl Apple {
    fn values(&self, name: &AtomIdent<'_>) -> Vec<String> {
        let data = self.0.get(name).into_iter().flat_map(Atom::data);
        data.filter_map(|data| match data {
            AtomData::UTF8(text) | AtomData::UTF16(text) => Some(text.clone()),
            _ => None,
        })
        .collect()
    }

    fn set(&mut self, name: AtomIdent<'static>, value: Option<AtomData>) {
        self.0.remove(&name).for_each(drop);
        if let Some(value) = value {
            self.0.insert(Atom::new(name, value));
        }
    }

    fn whole(&self, name: &AtomIdent<'_>) -> u32 {
        match self.0.get(name).and_then(|atom| atom.data().next()) {
            Some(AtomData::SignedInteger(number)) => u32::try_from(*number).unwrap_or(0),
            Some(AtomData::UnsignedInteger(number)) => *number,
            Some(AtomData::Unknown { data, .. }) if data.len() <= 4 => data
                .iter()
                .fold(0, |number, byte| number << 8 | u32::from(*byte)),
            _ => 0,
        }
    }

    fn set_whole(&mut self, name: AtomIdent<'static>, value: u32) {
        let number = i32::try_from(value).unwrap_or(0);
        self.set(
            name,
            (number > 0).then_some(AtomData::SignedInteger(number)),
        );
    }

    /// Two numbers that are kept as one: the third and fourth byte, and the fifth and sixth.
    fn pair(&self, name: &AtomIdent<'_>) -> (u16, u16) {
        let data = self.0.get(name).and_then(|atom| atom.data().next());
        match data {
            Some(AtomData::Unknown { data, .. }) if data.len() >= 6 => (
                u16::from_be_bytes([data[2], data[3]]),
                u16::from_be_bytes([data[4], data[5]]),
            ),
            _ => (0, 0),
        }
    }

    fn set_pair(&mut self, name: AtomIdent<'static>, (number, count): (u16, u16)) {
        let ([a, b], [c, d]) = (number.to_be_bytes(), count.to_be_bytes());
        let mut data = vec![0, 0, a, b, c, d];
        if name == TRACK {
            data.extend([0, 0]);
        }
        let value = AtomData::Unknown {
            code: DataType::Reserved,
            data,
        };
        self.set(name, (number > 0 || count > 0).then_some(value));
    }
}

impl Fields for Apple {
    fn text(&self, field: Text) -> Vec<String> {
        let mut values = self.values(&name(field));
        if values.is_empty() {
            values = other_name(field).map_or(values, |name| self.values(&name));
            if field == Text::AgeRating {
                for value in &mut values {
                    if let Some(rating) = value.split('|').nth(1) {
                        *value = rating.to_owned();
                    }
                }
            }
        }
        if !field.is_list() {
            return values;
        }
        let parts = values.iter().flat_map(|value| value.split(';'));
        parts.map(|part| part.trim().to_owned()).collect()
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        if let Some(other) = other_name(field) {
            self.0.remove(&other).for_each(drop);
        }
        // iTunes only shows the first of several.
        let value = (!values.is_empty()).then(|| AtomData::UTF8(values.join(BETWEEN)));
        self.set(name(field), value);
    }

    fn number(&self, field: Number) -> u32 {
        match field {
            Number::Year => self
                .values(&YEAR)
                .first()
                .map_or(0, |text| leading_number(text)),
            Number::Track => self.pair(&TRACK).0.into(),
            Number::TrackCount => self.pair(&TRACK).1.into(),
            Number::Disc => self.pair(&DISC).0.into(),
            Number::DiscCount => self.pair(&DISC).1.into(),
            Number::Tempo => self.whole(&TEMPO),
            Number::Season => self.whole(&SEASON),
            Number::Episode => self.whole(&EPISODE),
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let short = u16::try_from(value).unwrap_or(0);
        match field {
            Number::Year => {
                let year = (value > 0).then(|| AtomData::UTF8(value.to_string()));
                self.set(YEAR, year);
            }
            Number::Track => self.set_pair(TRACK, (short, self.pair(&TRACK).1)),
            Number::TrackCount => self.set_pair(TRACK, (self.pair(&TRACK).0, short)),
            Number::Disc => self.set_pair(DISC, (short, self.pair(&DISC).1)),
            Number::DiscCount => self.set_pair(DISC, (self.pair(&DISC).0, short)),
            Number::Season => self.set_whole(SEASON, value),
            Number::Episode => self.set_whole(EPISODE, value),
            Number::Tempo => {
                // Always two bytes, as iTunes wants.
                let tempo = AtomData::Unknown {
                    code: DataType::BeSignedInteger,
                    data: short.to_be_bytes().to_vec(),
                };
                self.set(TEMPO, (short > 0).then_some(tempo));
            }
        }
    }

    fn rating(&self) -> Option<f64> {
        let rating = self.values(&named("RATING"));
        rating.first().and_then(|rating| stars_of(rating))
    }

    fn set_rating(&mut self, stars: u8) {
        let hundredths = (u32::from(stars) * 20).to_string();
        let rating = (stars > 0).then_some(AtomData::UTF8(hundredths));
        self.set(named("RATING"), rating);
    }

    fn pictures(&self) -> Vec<Picture> {
        let pictures = self.0.pictures().into_iter().flatten();
        pictures.cloned().collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        self.0.remove_pictures();
        for picture in pictures {
            self.0.insert_picture(picture.clone());
        }
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        if length_of(file)? > SMALL {
            let mut data = Vec::new();
            if !self.0.is_empty() {
                self.0.dump_to(&mut data, options)?;
            }
            return Ok(movie::write(file, &data)?);
        }
        file.rewind()?;
        self.0.save_to(file, options)
    }
}
