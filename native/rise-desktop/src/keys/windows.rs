use super::{Command, Song, State, Tell};
use crate::said;
use windows::core::{Result, HSTRING};
use windows::Foundation::{EventRegistrationToken, TypedEventHandler};
use windows::Media::Playback::{MediaPlayer, MediaPlayerAudioCategory};
use windows::Media::{
    MediaPlaybackStatus, MediaPlaybackType, SystemMediaTransportControls,
    SystemMediaTransportControlsButton as Button,
};
use windows::Storage::Streams::{
    DataWriter, InMemoryRandomAccessStream, RandomAccessStreamReference,
};

/// The media controls, until it is dropped.
#[derive(Debug)]
pub struct Keys {
    /// Plays nothing. The controls belong to it.
    player: MediaPlayer,
    controls: SystemMediaTransportControls,
    pressed: EventRegistrationToken,
}

impl Keys {
    /// `tell` is called on any thread.
    pub fn open(tell: Tell) -> std::result::Result<Self, String> {
        Self::new(tell).map_err(|error| said(&error))
    }

    fn new(tell: Tell) -> Result<Self> {
        let player = MediaPlayer::new()?;
        player.CommandManager()?.SetIsEnabled(false)?;
        player.SetAudioCategory(MediaPlayerAudioCategory::Media)?;
        let controls = player.SystemMediaTransportControls()?;
        controls.SetIsEnabled(true)?;
        controls.SetIsPlayEnabled(true)?;
        controls.SetIsPauseEnabled(true)?;
        controls.SetIsStopEnabled(true)?;
        controls.SetIsNextEnabled(true)?;
        controls.SetIsPreviousEnabled(true)?;
        let pressed = controls.ButtonPressed(&TypedEventHandler::new(
            move |_,
                  pressed: &Option<
                windows::Media::SystemMediaTransportControlsButtonPressedEventArgs,
            >| {
                let Some(pressed) = pressed else {
                    return Ok(());
                };
                let command = match pressed.Button()? {
                    Button::Play => Command::Play,
                    Button::Pause => Command::Pause,
                    Button::Stop => Command::Stop,
                    Button::Next => Command::Next,
                    Button::Previous => Command::Previous,
                    _ => return Ok(()),
                };
                tell(command);
                Ok(())
            },
        ))?;
        Ok(Self {
            player,
            controls,
            pressed,
        })
    }

    pub fn show(&self, state: State) -> std::result::Result<(), String> {
        self.controls
            .SetPlaybackStatus(match state {
                State::Stopped => MediaPlaybackStatus::Stopped,
                State::Paused => MediaPlaybackStatus::Paused,
                State::Playing => MediaPlaybackStatus::Playing,
            })
            .map_err(|error| said(&error))
    }

    /// `cover` is a picture file, or empty.
    pub fn describe(&self, song: &Song, cover: &[u8]) -> std::result::Result<(), String> {
        let describe = || -> Result<()> {
            let shown = self.controls.DisplayUpdater()?;
            shown.ClearAll()?;
            shown.SetType(MediaPlaybackType::Music)?;
            let words = shown.MusicProperties()?;
            words.SetTitle(&HSTRING::from(&song.title))?;
            words.SetArtist(&HSTRING::from(&song.artist))?;
            words.SetAlbumTitle(&HSTRING::from(&song.album))?;
            if !cover.is_empty() {
                // The words are worth showing without it.
                if let Ok(picture) = picture(cover) {
                    shown.SetThumbnail(&picture)?;
                }
            }
            shown.Update()
        };
        describe().map_err(|error| said(&error))
    }
}

fn picture(cover: &[u8]) -> Result<RandomAccessStreamReference> {
    let stream = InMemoryRandomAccessStream::new()?;
    let writer = DataWriter::CreateDataWriter(&stream.GetOutputStreamAt(0)?)?;
    writer.WriteBytes(cover)?;
    writer.StoreAsync()?.get()?;
    writer.DetachStream()?;
    stream.Seek(0)?;
    RandomAccessStreamReference::CreateFromStream(&stream)
}

impl Drop for Keys {
    fn drop(&mut self) {
        // Nothing is left to do about one that is already gone.
        let _ = self.controls.RemoveButtonPressed(self.pressed);
        let _ = self.controls.SetIsEnabled(false);
        let _ = self.player.Close();
    }
}
