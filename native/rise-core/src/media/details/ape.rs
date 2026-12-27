//! The APE tag of Monkey's Audio, WavPack and Musepack files, and some MP3 files.

use std::fs::File;

use lofty::ape::{ApeItem, ApeTag};
use lofty::config::WriteOptions;
use lofty::error::FileEncodingError;
use lofty::picture::Picture;
use lofty::tag::{ItemValue, TagExt};

use super::{leading_number, pair_of, pair_text, Fields, Number, Text};

const PICTURE: &str = "Cover Art";

pub(super) struct Ape(pub ApeTag);

fn name(field: Text) -> &'static str {
    match field {
        Text::Title => "Title",
        Text::Subtitle => "Subtitle",
        Text::Description => "Description",
        Text::Comment => "Comment",
        Text::Performers => "Artist",
        Text::AlbumArtists => "Album Artist",
        Text::Composers => "Composer",
        Text::Conductor => "Conductor",
        Text::Album => "Album",
        Text::Genres => "Genre",
        Text::Grouping => "Grouping",
        Text::Copyright => "Copyright",
        Text::Lyrics => "Lyrics",
        Text::Directors => "Director",
        Text::Producers => "Producer",
        Text::Writers => "Writer",
        Text::Publisher => "Publisher",
        Text::EncodedBy => "EncodedBy",
        Text::AgeRating => "ContentRating",
        Text::Keywords => "Keywords",
        Text::Show => "Show",
        Text::Network => "Network",
    }
}

fn number_name(field: Number) -> &'static str {
    match field {
        Number::Year => "Year",
        Number::Track | Number::TrackCount => "Track",
        Number::Disc | Number::DiscCount => "Disc",
        Number::Tempo => "BPM",
        Number::Season => "Season",
        Number::Episode => "Episode",
    }
}

impl Ape {
    fn values(&self, name: &str) -> Vec<String> {
        match self.0.get(name).map(ApeItem::value) {
            Some(ItemValue::Text(text)) => text.split('\0').map(str::to_owned).collect(),
            _ => Vec::new(),
        }
    }

    fn set(&mut self, name: &str, value: Option<ItemValue>) {
        self.0.remove(name);
        // The names used here are all allowed.
        if let Some(Ok(item)) = value.map(|value| ApeItem::new(name.to_owned(), value)) {
            self.0.insert(item);
        }
    }

    fn pair(&self, name: &str) -> (u32, u32) {
        self.values(name).first().map_or((0, 0), |t| pair_of(t))
    }
}

impl Fields for Ape {
    fn text(&self, field: Text) -> Vec<String> {
        let values = self.values(name(field));
        if values.is_empty() && field == Text::AlbumArtists {
            return self.values("AlbumArtist");
        }
        values
    }

    fn set_text(&mut self, field: Text, values: &[String]) {
        if field == Text::AlbumArtists {
            self.0.remove("AlbumArtist");
        }
        let value = (!values.is_empty()).then(|| ItemValue::Text(values.join("\0")));
        self.set(name(field), value);
    }

    fn number(&self, field: Number) -> u32 {
        let name = number_name(field);
        match field {
            Number::Year | Number::Tempo | Number::Season | Number::Episode => {
                let values = self.values(name);
                values.first().map_or(0, |text| leading_number(text))
            }
            Number::Track | Number::Disc => self.pair(name).0,
            Number::TrackCount | Number::DiscCount => self.pair(name).1,
        }
    }

    fn set_number(&mut self, field: Number, value: u32) {
        let name = number_name(field);
        let (number, count) = self.pair(name);
        let text = match field {
            Number::Year | Number::Tempo | Number::Season | Number::Episode => {
                (value > 0).then(|| value.to_string())
            }
            Number::Track | Number::Disc => pair_text(value, count),
            Number::TrackCount | Number::DiscCount => pair_text(number, value),
        };
        self.set(name, text.map(ItemValue::Text));
    }

    fn pictures(&self) -> Vec<Picture> {
        let items = (&self.0).into_iter();
        items
            .filter(|item| item.key().starts_with(PICTURE))
            .filter_map(|item| match item.value() {
                ItemValue::Binary(data) => Picture::from_ape_bytes(item.key(), data).ok(),
                _ => None,
            })
            .collect()
    }

    fn set_pictures(&mut self, pictures: &[Picture]) {
        let names: Vec<_> = (&self.0)
            .into_iter()
            .map(|item| item.key().to_owned())
            .filter(|name| name.starts_with(PICTURE))
            .collect();
        for name in names {
            self.0.remove(&name);
        }
        for picture in pictures {
            if let Some(name) = picture.pic_type().as_ape_key() {
                self.set(name, Some(ItemValue::Binary(picture.as_ape_bytes())));
            }
        }
    }

    fn save(&self, file: &mut File, options: WriteOptions) -> Result<(), FileEncodingError> {
        self.0.save_to(file, options)
    }
}
