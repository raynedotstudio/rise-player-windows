//! The player (libmpv, loaded at runtime): opening, following on without a gap or with a crossfade,
//! smart volume and what is known about the open item. The shell draws the picture, with a render
//! context it makes on `rise_player_mpv_handle`.

use std::ffi::{c_char, c_void, CString};
use std::path::Path;
use std::sync::atomic::Ordering;

use rise_mpv::{Asked, LoadError, MpvError, NextSong, Player, Settings, VideoLook};
use serde_json::{Map, Value};

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, str_arg, write_out, FfiError, FfiResult, RiseBuffer,
    RiseStatus,
};
use crate::call::Args;
use crate::system;

/// A player. Opaque to callers. Every call is thread-safe.
#[derive(Debug)]
pub struct RisePlayer(Player);

/// Where an item is.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct RisePlayerState {
    pub playing: bool,
    pub seekable: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
}

/// Told what happens while playing, on the player's own thread: `event` is a JSON object, valid
/// during the call, whose `event` is `completed`, `advanced`, `failed` or `videoSize`.
pub type RisePlayerEvents = extern "C" fn(context: *mut c_void, event: *const c_char);

struct Listener {
    call: RisePlayerEvents,
    context: *mut c_void,
}

// SAFETY: the context is only handed back to the caller, who agreed to be called on any thread.
unsafe impl Send for Listener {}
// SAFETY: as above; and the player makes one call at a time.
unsafe impl Sync for Listener {}

impl Listener {
    fn tell(&self, event: &rise_mpv::PlayerEvent) {
        let text = serde_json::to_string(event).unwrap_or_default();
        // JSON holds no NUL, so this always succeeds.
        if let Ok(text) = CString::new(text) {
            (self.call)(self.context, text.as_ptr());
        }
    }
}

impl From<MpvError> for FfiError {
    fn from(error: MpvError) -> Self {
        let status = match error {
            MpvError::Load(_) => RiseStatus::NotFound,
            MpvError::InvalidString => RiseStatus::InvalidArgument,
            MpvError::Api(..) => RiseStatus::Engine,
        };
        Self::new(status, error.to_string())
    }
}

impl From<LoadError> for FfiError {
    fn from(error: LoadError) -> Self {
        let status = match error {
            LoadError::Superseded | LoadError::Closed => RiseStatus::Cancelled,
            LoadError::TimedOut => RiseStatus::TimedOut,
            LoadError::Failed(_) => RiseStatus::Engine,
        };
        Self::new(status, error.to_string())
    }
}

/// Loads libmpv from `library_path`, starts a player and writes its handle to `out`.
/// `settings_json` has the members of `rise_mpv::Settings`, all optional: `options` (mpv options of
/// the shell's own), `loudnessLog`, `plugins`, `volume`, `volumeBoost`, `crossfadeSeconds` and `smartVolume`.
/// Fails with `NotFound` when libmpv cannot be loaded.
///
/// End with `rise_player_shut_down`, then `rise_player_close`.
///
/// # Safety
/// Both strings must be valid string arguments and `out` writable. `events` must be callable from
/// any thread with `context` until `rise_player_shut_down` returns.
#[no_mangle]
pub unsafe extern "C" fn rise_player_open(
    library_path: *const c_char,
    settings_json: *const c_char,
    events: RisePlayerEvents,
    context: *mut c_void,
    out: *mut *mut RisePlayer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (library, settings) = unsafe {
            (
                str_arg(library_path, "library_path")?,
                json_arg::<Settings>(settings_json, "settings_json")?,
            )
        };
        let listener = Listener {
            call: events,
            context,
        };
        let player = Player::open(Path::new(library), &settings, move |event| {
            listener.tell(&event);
        })?;
        // SAFETY: caller contract.
        unsafe { write_out(out, Box::into_raw(Box::new(RisePlayer(player))), "out") }
    })
}

/// Stops the player for good, and makes a `rise_player_load` in progress return. No event comes
/// after this, unless it is called from one. Render contexts must have been freed.
///
/// # Safety
/// `player` must be a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_player_shut_down(player: *const RisePlayer) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        unsafe { handle_arg(player, "player") }?.0.close();
        Ok(())
    })
}

/// Releases a player. Null is ignored.
///
/// # Safety
/// `player` must be null or a handle from `rise_player_open` that is not in use and not used again.
#[no_mangle]
pub unsafe extern "C" fn rise_player_close(player: *mut RisePlayer) {
    if !player.is_null() {
        // SAFETY: the caller hands back ownership of a pointer from Box::into_raw.
        drop(unsafe { Box::from_raw(player) });
    }
}

/// The player's `mpv_handle*`, to make a render context or add a stream protocol with. It is valid
/// until `rise_player_close`, and must not be destroyed or waited on for events.
///
/// # Safety
/// `player` must be null or a live handle.
#[no_mangle]
pub unsafe extern "C" fn rise_player_mpv_handle(player: *const RisePlayer) -> *mut c_void {
    // SAFETY: caller contract.
    unsafe { player.as_ref() }.map_or(std::ptr::null_mut(), |player| player.0.mpv().raw_handle())
}

/// Opens an item and waits until it plays, or is ready if it is to start paused.
/// `request_json` has the members of `rise_mpv::Asked`; only `path` is required. Writes what
/// was opened as JSON (`rise_mpv::Opened`). Fails with `Cancelled` when something else is
/// opened meanwhile, and with `TimedOut` when nothing answers.
///
/// # Safety
/// `player` must be a live handle, `request_json` a valid string argument and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_player_load(
    player: *const RisePlayer,
    request_json: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (player, request) = unsafe {
            (
                handle_arg(player, "player")?,
                json_arg::<Asked>(request_json, "request_json")?,
            )
        };
        let loaded = json_buffer(&player.0.open_item(request)?)?;
        check_qualities(&player.0);
        // SAFETY: caller contract.
        unsafe { write_out(out, loaded, "out") }
    })
}

/// Finds out in the background whether some qualities of an online video can be offered.
fn check_qualities(player: &Player) {
    if let Some((check, is_whole)) = player.uncertain() {
        // Without the thread they are not offered.
        let _ = std::thread::Builder::new()
            .name("Rise qualities".to_owned())
            .spawn(move || {
                let is_served = rise_http::has_byte(&check.url, check.at, system::proxy_script());
                is_whole.store(is_served, Ordering::Relaxed);
            });
    }
}

/// Writes where the open item is. It never waits for mpv, so it can be asked from the thread that
/// draws, as often as needed.
///
/// # Safety
/// `player` must be a live handle and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_player_state(
    player: *const RisePlayer,
    out: *mut RisePlayerState,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let state = unsafe { handle_arg(player, "player") }?.0.now();
        let state = RisePlayerState {
            playing: state.playing,
            seekable: state.seekable,
            position_ms: state.position_ms,
            duration_ms: state.duration_ms,
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, state, "out") }
    })
}

/// Everything else a player does, by name, with its arguments as a JSON object and its answer as
/// JSON (`null` where there is none). The names and arguments are in the table in `run`.
///
/// # Safety
/// `player` must be a live handle, `method` and `args` valid string arguments and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_player_call(
    player: *const RisePlayer,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (player, method, args) = unsafe {
            (
                handle_arg(player, "player")?,
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let answer = run(&player.0, method, &args)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

fn run(player: &Player, method: &str, a: &Args) -> FfiResult<RiseBuffer> {
    match method {
        "beginOpen" => player.begin_open(),
        "cancelLoad" => player.cancel_load(),
        "setNext" => player.set_next_soon(a.get::<Option<NextSong>>("next")?),
        "togglePause" => {
            player.toggle_pause()?;
            player.look();
        }
        "stop" => {
            player.stop()?;
            player.look();
        }
        // So that a file can be written to. Null when it is another one that plays.
        "letGo" => {
            let held = player.let_go(&a.get::<Vec<String>>("paths")?)?;
            player.look();
            return json_buffer(&held);
        }
        "seek" => player.seek_soon(a.get("positionMs")?),
        "volume" => return json_buffer(&player.volume()),
        "setVolume" => player.set_volume(a.get("percent")?)?,
        "setVolumeBoost" => player.set_volume_boost(a.get("percent")?)?,
        "setCrossfade" => player.set_crossfade(a.get("seconds")?),
        "setSmartVolume" => player.set_smart_volume(a.get("on")?)?,
        // What the listener changes. `of` is `audio`, `subtitles` or `secondSubtitles`.
        "setSpeed" => player.set_speed(a.get("speed")?)?,
        "togglePitch" => return json_buffer(&player.toggle_pitch()?),
        "setRepeats" => player.set_repeats(a.get("on")?)?,
        "isMuted" => return json_buffer(&player.is_muted()),
        "setMuted" => player.set_muted(a.get("on")?)?,
        "chooseTrack" => {
            return json_buffer(&player.choose_track(a.get("of")?, a.get("track")?)?);
        }
        "addTrack" => player.add_track(a.get("of")?, a.text("file")?)?,
        "loadPlugin" => player.load_plugin(a.text("file")?)?,
        "savePicture" => return json_buffer(&player.save_picture(a.text("file")?)?),
        "delay" => return json_buffer(&player.delay(a.get("of")?)),
        "setDelay" => player.set_delay(a.get("of")?, a.get("seconds")?)?,
        "clearLoop" => player.clear_loop()?,
        "setAudioDevice" => player.set_audio_device(a.text("name")?)?,
        "setVideoLook" => {
            let adjustments = a.get::<Map<String, Value>>("adjustments")?.into_iter();
            let adjustments = adjustments.map(|(name, by)| (name, by.as_f64().unwrap_or(0.0)));
            player.set_video_look(&VideoLook {
                adjustments: adjustments.collect(),
                deinterlace: a.get("deinterlace")?,
                deband: a.get("deband")?,
            })?;
        }
        "setSubtitleStyle" => player.set_subtitle_style(&a.get("style")?)?,
        "followSubtitles" => player.follow_subtitles()?,
        "loadedMs" => return json_buffer(&player.loaded_ms()),
        "features" => return json_buffer(&player.features()),
        "readings" => return json_buffer(&player.readings(a.get("isVideo")?)),
        "videoAspect" => return json_buffer(&player.video_aspect()),
        "online" => return json_buffer(&player.online()),
        "chooseQuality" => player.choose_quality(a.get("quality")?, a.get("limit")?)?,
        "isQualityAutomatic" => return json_buffer(&player.is_quality_automatic()),
        "setHardwareDecoding" => player.set_hardware_decoding(a.get("on")?)?,
        "setFit" => player.set_fit(a.get("fit")?)?,
        // `shader` is where the shell has the one for this.
        "lookAround" => player.look_around(a.get("view")?, a.text("shader")?)?,
        "tracks" => return json_buffer(&player.tracks()),
        "chapters" => return json_buffer(&player.chapters(a.get("durationMs")?)),
        "disc" => return json_buffer(&player.disc()),
        "playTitle" => player.play_title(a.get("number")?)?,
        "openDiscMenu" => player.open_disc_menu()?,
        "pressInDiscMenu" => player.press_in_disc_menu(a.text("key")?)?,
        "pointInDiscMenu" => {
            player.point_in_disc_menu(a.get("x")?, a.get("y")?, a.get("click")?)?;
        }
        "preloadCover" => player.preload_cover(a.text("path")?),
        // The picture itself, and not as JSON. Empty when there is none.
        "cover" => {
            let cover = player.cover(a.text("path")?);
            return Ok(cover.map_or_else(RiseBuffer::empty, |cover| {
                RiseBuffer::from_vec(cover.to_vec())
            }));
        }
        "metadata" => return json_buffer(&player.metadata()),
        "audioDevices" => return json_buffer(&player.audio_devices()),
        // Anything of mpv's own. A property that is unavailable right now reads as empty.
        "get" => {
            let value = player.mpv().get_property(a.text("name")?)?;
            return json_buffer(&value.unwrap_or_default());
        }
        "set" => player
            .mpv()
            .set_property(a.text("name")?, a.text("value")?)?,
        "command" => {
            let words: Vec<String> = a.get("words")?;
            if words.is_empty() {
                return Err(FfiError::invalid("a command needs at least a name"));
            }
            let words: Vec<&str> = words.iter().map(String::as_str).collect();
            player.mpv().command(&words)?;
        }
        "commandLine" => player.mpv().command_line(a.text("line")?)?,
        _ => return Err(FfiError::invalid(format!("unknown method `{method}`"))),
    }
    json_buffer(&Value::Null)
}

#[cfg(test)]
mod tests {
    use super::*;

    extern "C" fn ignore(_: *mut c_void, _: *const c_char) {}

    #[test]
    fn a_missing_libmpv_is_reported_as_not_found() {
        let library = CString::new("definitely-not-libmpv-2.dll").expect("path");
        let settings = CString::new("{}").expect("settings");
        let mut player = std::ptr::null_mut();
        // SAFETY: valid arguments; nothing is created on failure.
        let status = unsafe {
            rise_player_open(
                library.as_ptr(),
                settings.as_ptr(),
                ignore,
                std::ptr::null_mut(),
                &mut player,
            )
        };
        assert_eq!(status, RiseStatus::NotFound);
        assert!(player.is_null());
    }
}
