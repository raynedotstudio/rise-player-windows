//! MPRIS, which GNOME, KDE and the media keys of most desktops use.

use super::{Command, Song, State, Tell};
use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, Ordering};
use zbus::blocking::{connection, Connection};
use zbus::interface;
use zbus::zvariant::{ObjectPath, OwnedValue, Value};

const PATH: &str = "/org/mpris/MediaPlayer2";

struct App;

#[interface(name = "org.mpris.MediaPlayer2")]
impl App {
    fn raise(&self) {}
    fn quit(&self) {}
    #[zbus(property)]
    fn can_quit(&self) -> bool {
        false
    }
    #[zbus(property)]
    fn can_raise(&self) -> bool {
        false
    }
    #[zbus(property)]
    fn has_track_list(&self) -> bool {
        false
    }
    #[zbus(property)]
    fn identity(&self) -> &str {
        "Rise Player"
    }
    #[zbus(property)]
    fn desktop_entry(&self) -> &str {
        "rise-player"
    }
    #[zbus(property)]
    fn supported_uri_schemes(&self) -> Vec<String> {
        Vec::new()
    }
    #[zbus(property)]
    fn supported_mime_types(&self) -> Vec<String> {
        Vec::new()
    }
}

struct Player {
    tell: Tell,
    state: State,
    song: Song,
    cover: Option<String>,
    number: u32,
}

#[interface(name = "org.mpris.MediaPlayer2.Player")]
impl Player {
    fn next(&self) {
        (self.tell)(Command::Next);
    }
    fn previous(&self) {
        (self.tell)(Command::Previous);
    }
    fn pause(&self) {
        (self.tell)(Command::Pause);
    }
    fn play_pause(&self) {
        (self.tell)(Command::Toggle);
    }
    fn stop(&self) {
        (self.tell)(Command::Stop);
    }
    fn play(&self) {
        (self.tell)(Command::Play);
    }
    #[zbus(property)]
    fn playback_status(&self) -> &str {
        match self.state {
            State::Stopped => "Stopped",
            State::Paused => "Paused",
            State::Playing => "Playing",
        }
    }
    #[zbus(property)]
    fn metadata(&self) -> HashMap<String, OwnedValue> {
        let song = &self.song;
        let track = format!("/org/rise/player/track/{}", self.number);
        let mut all: Vec<(&str, Value<'_>)> = vec![
            ("xesam:title", song.title.as_str().into()),
            ("xesam:artist", vec![song.artist.as_str()].into()),
            ("xesam:album", song.album.as_str().into()),
        ];
        if let Ok(track) = ObjectPath::try_from(track) {
            all.push(("mpris:trackid", track.into()));
        }
        if let Some(cover) = &self.cover {
            all.push(("mpris:artUrl", cover.as_str().into()));
        }
        all.into_iter()
            .filter_map(|(name, value)| Some((name.to_owned(), value.try_to_owned().ok()?)))
            .collect()
    }
    #[zbus(property)]
    fn rate(&self) -> f64 {
        1.0
    }
    #[zbus(property)]
    fn minimum_rate(&self) -> f64 {
        1.0
    }
    #[zbus(property)]
    fn maximum_rate(&self) -> f64 {
        1.0
    }
    #[zbus(property)]
    fn volume(&self) -> f64 {
        1.0
    }
    #[zbus(property(emits_changed_signal = "false"))]
    fn position(&self) -> i64 {
        0
    }
    #[zbus(property)]
    fn can_go_next(&self) -> bool {
        true
    }
    #[zbus(property)]
    fn can_go_previous(&self) -> bool {
        true
    }
    #[zbus(property)]
    fn can_play(&self) -> bool {
        true
    }
    #[zbus(property)]
    fn can_pause(&self) -> bool {
        true
    }
    #[zbus(property)]
    fn can_seek(&self) -> bool {
        false
    }
    #[zbus(property)]
    fn can_control(&self) -> bool {
        true
    }
}

/// The media controls, until it is dropped.
#[derive(Debug)]
pub struct Keys {
    bus: Connection,
    /// The cover crosses as the address of a file. A new name each time, as desktops keep the old
    /// picture for the old name.
    covers: PathBuf,
    number: AtomicU32,
}

impl Keys {
    /// `tell` is called on any thread.
    pub fn open(tell: Tell) -> Result<Self, String> {
        let process = std::process::id();
        let player = Player {
            tell,
            state: State::Stopped,
            song: Song::default(),
            cover: None,
            number: 0,
        };
        let open = || -> zbus::Result<Connection> {
            connection::Builder::session()?
                // Each running app has a name of its own.
                .name(format!(
                    "org.mpris.MediaPlayer2.rise_player.instance{process}"
                ))?
                .serve_at(PATH, App)?
                .serve_at(PATH, player)?
                .build()
        };
        Ok(Self {
            bus: open().map_err(|error| error.to_string())?,
            covers: std::env::temp_dir().join(format!("rise-player-covers-{process}")),
            number: AtomicU32::new(0),
        })
    }

    pub fn show(&self, state: State) -> Result<(), String> {
        let show = || -> zbus::Result<()> {
            let player = self.bus.object_server().interface::<_, Player>(PATH)?;
            player.get_mut().state = state;
            let shown = player.get();
            zbus::block_on(shown.playback_status_changed(player.signal_context()))
        };
        show().map_err(|error| error.to_string())
    }

    /// `cover` is a picture file, or empty.
    pub fn describe(&self, song: &Song, cover: &[u8]) -> Result<(), String> {
        let number = self.number.fetch_add(1, Ordering::Relaxed) + 1;
        // The words are worth showing without it.
        let cover = self.keep(number, cover).ok().flatten();
        let describe = || -> zbus::Result<()> {
            let player = self.bus.object_server().interface::<_, Player>(PATH)?;
            {
                let mut shown = player.get_mut();
                shown.song = song.clone();
                shown.cover = cover;
                shown.number = number;
            }
            let shown = player.get();
            zbus::block_on(shown.metadata_changed(player.signal_context()))
        };
        describe().map_err(|error| error.to_string())
    }

    fn keep(&self, number: u32, cover: &[u8]) -> std::io::Result<Option<String>> {
        // The one before may still be being read; older ones are not.
        let _ = std::fs::remove_file(self.covers.join(number.wrapping_sub(2).to_string()));
        if cover.is_empty() {
            return Ok(None);
        }
        std::fs::create_dir_all(&self.covers)?;
        let file = self.covers.join(number.to_string());
        std::fs::write(&file, cover)?;
        Ok(Some(crate::shell::file_address(&file)))
    }
}

impl Drop for Keys {
    fn drop(&mut self) {
        // They are in the folder for temporary files, so the system clears what stays.
        let _ = std::fs::remove_dir_all(&self.covers);
    }
}
