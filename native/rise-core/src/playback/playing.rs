//! Which row of a list is the song that plays.

use serde::Deserialize;

use super::smart::song_key;
use crate::streaming::item_ref;
use crate::text::same_ignoring_case;

/// A row of a list, as far as this goes.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Row {
    pub paths: Vec<String>,
    /// Where else the library has the song.
    pub elsewhere: Vec<String>,
    pub title: String,
    pub artist: String,
}

/// The song that plays.
#[derive(Debug, Clone, Deserialize)]
pub struct Song {
    pub path: String,
    pub title: String,
    pub artist: String,
}

/// Whether `row` is the song that plays, from wherever that is. A song on a service's own page carries
/// its link, and can play from another place that has it too, so it is also known by its name.
pub fn is_row_of(row: &Row, song: &Song) -> bool {
    let Some(first) = row.paths.first() else {
        return false;
    };
    let mut paths = row.paths.iter().chain(&row.elsewhere);
    if paths.any(|path| same_ignoring_case(path, &song.path)) {
        return true;
    }
    if !first
        .get(..4)
        .is_some_and(|start| start.eq_ignore_ascii_case("http"))
    {
        return false;
    }
    let link = item_ref::parse(first).and_then(|link| link.queue_path());
    link.as_ref() == Some(&song.path)
        || song_key(&row.title, &row.artist) == song_key(&song.title, &song.artist)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(path: &str, title: &str) -> Row {
        Row {
            paths: vec![path.into()],
            title: title.into(),
            artist: "Band".into(),
            ..Row::default()
        }
    }

    #[test]
    fn a_song_is_known_by_its_place_its_link_or_its_name() {
        let playing = |path: &str| Song {
            path: path.into(),
            title: "Song!".into(),
            artist: "band".into(),
        };
        assert!(is_row_of(&row("C:/a.mp3", "x"), &playing("c:/A.mp3")));
        // Two files of one name are two songs.
        assert!(!is_row_of(&row("C:/a.mp3", "Song"), &playing("C:/b.mp3")));
        let copy = Row {
            elsewhere: vec!["C:/b.mp3".into()],
            ..row("C:/a.mp3", "Song")
        };
        assert!(is_row_of(&copy, &playing("C:/b.mp3")));

        let apple = "https://music.apple.com/us/song/1440";
        assert!(is_row_of(
            &row(apple, "x"),
            &playing("applemusic://song/1440")
        ));
        assert!(!is_row_of(
            &row(apple, "x"),
            &playing("applemusic://song/1441")
        ));
        assert!(is_row_of(&row(apple, "Song"), &playing("C:/b.mp3")));
        assert!(!is_row_of(&Row::default(), &playing("C:/b.mp3")));
    }
}
