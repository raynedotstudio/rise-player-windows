//! What the listener said about being suggested songs: those they want less often, those they never
//! want, and their favourites. Smart queue goes by it, whichever source its songs come from.

use std::collections::HashSet;
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::smart::song_key;
use crate::error::CoreResult;
use crate::library::fold_case;
use crate::settings::Store;
use crate::tasks::lock;
use crate::text::{is_blank, match_key};

const KEY: &str = "Library.Suggestions";

/// How often a song may be suggested.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Suggest {
    #[default]
    Normally,
    Less,
    Never,
}

/// A song as it is known here: by its path, or from another source by its title and artist.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct NamedSong {
    pub path: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub artist: String,
}

impl NamedSong {
    fn keys(&self) -> [Option<String>; 2] {
        [
            (!is_blank(&self.path)).then(|| fold_case(&self.path)),
            (!is_blank(&self.title)).then(|| song_key(&self.title, &self.artist)),
        ]
    }
}

/// What the listener said, for choosing songs by. A song is in a set by its path and by its key.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Taste {
    less: HashSet<String>,
    never: HashSet<String>,
    favourites: HashSet<String>,
    favourite_artists: HashSet<String>,
}

/// What a [`Taste`] says of one song.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Liking {
    #[default]
    Usual,
    Favourite,
    /// By the artist of a favourite.
    FavouriteArtist,
    Less,
    Never,
}

impl Taste {
    pub fn of(&self, path: &str, title: &str, artist: &str) -> Liking {
        let song = NamedSong {
            path: path.to_owned(),
            title: title.to_owned(),
            artist: artist.to_owned(),
        };
        let keys = song.keys();
        let is_in = |set: &HashSet<String>| keys.iter().flatten().any(|key| set.contains(key));
        if is_in(&self.never) {
            Liking::Never
        } else if is_in(&self.less) {
            Liking::Less
        } else if is_in(&self.favourites) {
            Liking::Favourite
        } else if self.favourite_artists.contains(&match_key(artist)) {
            Liking::FavouriteArtist
        } else {
            Liking::Usual
        }
    }
}

/// How many songs are held back.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
pub struct HeldBack {
    pub less: usize,
    pub never: usize,
}

struct Judged {
    suggest: Suggest,
    song: NamedSong,
}

impl Judged {
    /// The path is compared too, as a song without a title has nothing else.
    fn is_of(&self, keys: &[Option<String>; 2]) -> bool {
        let own = self.song.keys();
        own.iter()
            .zip(keys)
            .any(|(own, key)| own.is_some() && own == key)
    }
}

/// The songs held back, which the settings keep as text: one a line, of its path, title and artist
/// after `less` or `never`, with tabs between them.
#[derive(Debug)]
pub struct Suggestions<'a>(&'a Mutex<Store>);

fn parse(text: &str) -> Vec<Judged> {
    let read = |line: &str| {
        let mut fields = line.split('\t');
        Some(Judged {
            suggest: match fields.next()? {
                "less" => Suggest::Less,
                "never" => Suggest::Never,
                _ => return None,
            },
            song: NamedSong {
                path: fields.next()?.to_owned(),
                title: fields.next().unwrap_or("").to_owned(),
                artist: fields.next().unwrap_or("").to_owned(),
            },
        })
    };
    text.lines().filter_map(read).collect()
}

fn format(songs: &[Judged]) -> String {
    let field = |text: &str| text.replace(['\t', '\r', '\n'], " ");
    let write = |judged: &Judged| {
        let suggest = match judged.suggest {
            Suggest::Never => "never",
            _ => "less",
        };
        let song = &judged.song;
        [
            suggest,
            &field(&song.path),
            &field(&song.title),
            &field(&song.artist),
        ]
        .join("\t")
    };
    songs.iter().map(write).collect::<Vec<_>>().join("\n")
}

impl<'a> Suggestions<'a> {
    pub fn new(settings: &'a Mutex<Store>) -> Self {
        Self(settings)
    }

    fn all(&self) -> Vec<Judged> {
        parse(lock(self.0).get(KEY).as_str().unwrap_or(""))
    }

    /// What was said of these songs, or `None` when that is not the same for each.
    pub fn said_of(&self, songs: &[NamedSong]) -> Option<Suggest> {
        let all = self.all();
        let said = |song: &NamedSong| {
            let keys = song.keys();
            let judged = all.iter().find(|judged| judged.is_of(&keys));
            judged.map_or(Suggest::Normally, |judged| judged.suggest)
        };
        let mut said = songs.iter().map(said);
        let first = said.next()?;
        said.all(|other| other == first).then_some(first)
    }

    pub fn set(&self, songs: &[NamedSong], suggest: Suggest) -> CoreResult<()> {
        let keys: HashSet<String> = songs.iter().flat_map(NamedSong::keys).flatten().collect();
        let mut settings = lock(self.0);
        let mut all = parse(settings.get(KEY).as_str().unwrap_or(""));
        all.retain(|judged| {
            let mut own = judged.song.keys().into_iter().flatten();
            !own.any(|key| keys.contains(&key))
        });
        if suggest != Suggest::Normally {
            let mut known = HashSet::new();
            let new = songs.iter().filter(|song| known.insert(song.keys()));
            all.extend(new.cloned().map(|song| Judged { suggest, song }));
        }
        if all.is_empty() {
            settings.remove(KEY)
        } else {
            settings.set(KEY, &Value::from(format(&all)))
        }
    }

    pub fn count(&self) -> HeldBack {
        let mut held = HeldBack::default();
        for judged in self.all() {
            match judged.suggest {
                Suggest::Never => held.never += 1,
                _ => held.less += 1,
            }
        }
        held
    }

    pub fn clear(&self) -> CoreResult<()> {
        lock(self.0).remove(KEY)
    }

    /// Everything to choose by, with the listener's favourites.
    pub fn taste(&self, favourites: &[NamedSong]) -> Taste {
        let mut taste = Taste::default();
        for judged in self.all() {
            let set = match judged.suggest {
                Suggest::Never => &mut taste.never,
                _ => &mut taste.less,
            };
            set.extend(judged.song.keys().into_iter().flatten());
        }
        for song in favourites {
            taste.favourites.extend(song.keys().into_iter().flatten());
            let artist = match_key(&song.artist);
            if !artist.is_empty() {
                taste.favourite_artists.insert(artist);
            }
        }
        taste
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn song(path: &str, title: &str, artist: &str) -> NamedSong {
        NamedSong {
            path: path.into(),
            title: title.into(),
            artist: artist.into(),
        }
    }

    #[test]
    fn songs_are_held_back_whatever_their_source() {
        let folder = std::env::temp_dir().join(format!("rise-taste-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).expect("folder");
        let (store, _) = Store::open(&folder.join("settings.json")).expect("settings");
        let settings = Mutex::new(store);
        let suggestions = Suggestions::new(&settings);

        let (file, untitled) = (song("C:\\a.mp3", "One", "Band"), song("C:\\b.mp3", "", ""));
        let streamed = song("applemusic://song/1", "one!", "BAND");
        let of = |song: &NamedSong| suggestions.said_of(std::slice::from_ref(song));
        assert_eq!(of(&file), Some(Suggest::Normally));
        let both = [file.clone(), untitled.clone()];
        suggestions.set(&both, Suggest::Never).expect("set");
        assert_eq!(of(&streamed), Some(Suggest::Never));
        assert_eq!(of(&song("c:\\B.mp3", "", "")), Some(Suggest::Never));
        // Songs without a title are not all one song.
        assert_eq!(of(&song("C:\\c.mp3", "", "")), Some(Suggest::Normally));

        suggestions
            .set(std::slice::from_ref(&streamed), Suggest::Less)
            .expect("set");
        assert_eq!(suggestions.said_of(&both), None);
        assert_eq!(suggestions.count(), HeldBack { less: 1, never: 1 });

        let favourite = song("C:\\f.mp3", "Loved", "Singer");
        let taste = suggestions.taste(&[favourite]);
        let liking = |path: &str, title: &str, artist: &str| taste.of(path, title, artist);
        assert_eq!(liking("C:\\a.mp3", "", ""), Liking::Usual);
        assert_eq!(liking("x", "One", "Band"), Liking::Less);
        assert_eq!(liking("C:\\B.MP3", "Any", ""), Liking::Never);
        assert_eq!(liking("x", "loved", "singer"), Liking::Favourite);
        assert_eq!(liking("x", "Other", "Singer"), Liking::FavouriteArtist);
        assert_eq!(liking("x", "Other", ""), Liking::Usual);

        suggestions.set(&both, Suggest::Normally).expect("set");
        assert_eq!(suggestions.count(), HeldBack::default());
        suggestions.set(&both, Suggest::Less).expect("set");
        suggestions.clear().expect("cleared");
        assert_eq!(of(&file), Some(Suggest::Normally));
        let _ = std::fs::remove_dir_all(&folder);
    }
}
