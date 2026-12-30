//! Now Playing. The commands arrive once the app's main run loop runs.

use super::{Command, Song, State, Tell};
use block2::RcBlock;
use objc2::rc::Retained;
use objc2::runtime::AnyObject;
use objc2::AllocAnyThread;
use objc2_app_kit::NSImage;
use objc2_foundation::{NSData, NSMutableDictionary, NSSize, NSString};
use objc2_media_player::{
    MPMediaItemArtwork, MPMediaItemPropertyAlbumTitle, MPMediaItemPropertyArtist,
    MPMediaItemPropertyArtwork, MPMediaItemPropertyTitle, MPNowPlayingInfoCenter,
    MPNowPlayingPlaybackState, MPRemoteCommand, MPRemoteCommandCenter, MPRemoteCommandEvent,
    MPRemoteCommandHandlerStatus,
};
use std::ptr::NonNull;
use std::sync::Arc;

/// The media controls, until it is dropped.
#[derive(Debug)]
pub struct Keys {
    handlers: Vec<(Retained<MPRemoteCommand>, Retained<AnyObject>)>,
}

// SAFETY: What it holds is only given back to the command centre, which can be used on any thread.
unsafe impl Send for Keys {}
// SAFETY: As above, and nothing changes in it until it is dropped.
unsafe impl Sync for Keys {}

impl Keys {
    /// `tell` is called on the main thread.
    pub fn open(tell: Tell) -> Result<Self, String> {
        let tell: Arc<dyn Fn(Command) + Send + Sync> = tell.into();
        // SAFETY: The shared one is always there, and each command belongs to it.
        let commands = unsafe {
            let all = MPRemoteCommandCenter::sharedCommandCenter();
            [
                (all.playCommand(), Command::Play),
                (all.pauseCommand(), Command::Pause),
                (all.togglePlayPauseCommand(), Command::Toggle),
                (all.stopCommand(), Command::Stop),
                (all.nextTrackCommand(), Command::Next),
                (all.previousTrackCommand(), Command::Previous),
            ]
        };
        let handlers = commands
            .into_iter()
            .map(|(key, command)| {
                let tell = Arc::clone(&tell);
                let pressed = RcBlock::new(move |_: NonNull<MPRemoteCommandEvent>| {
                    tell(command);
                    MPRemoteCommandHandlerStatus::Success
                });
                // SAFETY: The block is of the kind that is asked for, and can be called anywhere.
                let handler = unsafe {
                    key.setEnabled(true);
                    key.addTargetWithHandler(&pressed)
                };
                (key, handler)
            })
            .collect();
        Ok(Self { handlers })
    }

    pub fn show(&self, state: State) -> Result<(), String> {
        // SAFETY: It can be told on any thread.
        unsafe {
            MPNowPlayingInfoCenter::defaultCenter().setPlaybackState(match state {
                State::Stopped => MPNowPlayingPlaybackState::Stopped,
                State::Paused => MPNowPlayingPlaybackState::Paused,
                State::Playing => MPNowPlayingPlaybackState::Playing,
            });
        }
        Ok(())
    }

    /// `cover` is a picture file, or empty.
    pub fn describe(&self, song: &Song, cover: &[u8]) -> Result<(), String> {
        let words = NSMutableDictionary::<NSString, AnyObject>::new();
        // SAFETY: The names are constants of the framework, each with the kind of value it takes.
        unsafe {
            for (name, value) in [
                (MPMediaItemPropertyTitle, &song.title),
                (MPMediaItemPropertyArtist, &song.artist),
                (MPMediaItemPropertyAlbumTitle, &song.album),
            ] {
                words.insert(name, NSString::from_str(value).as_ref());
            }
            if let Some(picture) = picture(cover) {
                words.insert(MPMediaItemPropertyArtwork, picture.as_ref());
            }
            MPNowPlayingInfoCenter::defaultCenter().setNowPlayingInfo(Some(&words));
        }
        Ok(())
    }
}

fn picture(cover: &[u8]) -> Option<Retained<MPMediaItemArtwork>> {
    if cover.is_empty() {
        return None;
    }
    let image = NSImage::initWithData(NSImage::alloc(), &NSData::with_bytes(cover))?;
    let size = image.size();
    let give = RcBlock::new(move |_: NSSize| {
        NonNull::new(Retained::as_ptr(&image).cast_mut()).expect("an object is somewhere")
    });
    // SAFETY: The block keeps the picture that it gives.
    Some(unsafe {
        MPMediaItemArtwork::initWithBoundsSize_requestHandler(
            MPMediaItemArtwork::alloc(),
            size,
            &give,
        )
    })
}

impl Drop for Keys {
    fn drop(&mut self) {
        for (key, handler) in &self.handlers {
            // SAFETY: Each handler came from its key.
            unsafe { key.removeTarget(Some(handler)) };
        }
        // SAFETY: It can be told on any thread.
        unsafe { MPNowPlayingInfoCenter::defaultCenter().setNowPlayingInfo(None) };
    }
}
