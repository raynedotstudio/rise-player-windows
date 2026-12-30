//! Plays short generated sounds to no audio device, with the libmpv the Windows app ships or the one
//! the system has. Where there is none there is nothing to test with, and each test says so and
//! passes.

use std::collections::BTreeMap;
use std::f64::consts::TAU;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{channel, Receiver};
use std::sync::Arc;
use std::time::{Duration, Instant};

use rise_core::media::spherical::Layout;
use rise_core::playback::sphere::View;
use rise_mpv::{
    Asked, Chosen, Conversion, ConvertError, Direct, Fit, Kind, LoadError, LoadRequest,
    LoudnessMeter, NextSong, Player, PlayerEvent, QualityLimit, Settings, TrackUse, VideoLook,
};

const PATIENCE: Duration = Duration::from_secs(10);

/// The system's libmpv, as Linux distributions and Homebrew name it.
#[cfg(unix)]
fn library() -> Option<PathBuf> {
    let names = [
        "libmpv.so.2",
        "libmpv.2.dylib",
        "/opt/homebrew/lib/libmpv.2.dylib",
    ];
    let is_there = |name: &&str| {
        // SAFETY: loading libmpv runs its initialisers, which ask nothing of us.
        unsafe { libloading::Library::new(name) }.is_ok()
    };
    let found = names.into_iter().find(is_there).map(PathBuf::from);
    if found.is_none() {
        eprintln!("skipped: no libmpv on this system");
    }
    found
}

#[cfg(windows)]
fn library() -> Option<PathBuf> {
    let architecture = if cfg!(target_arch = "aarch64") {
        "ARM64"
    } else if cfg!(target_arch = "x86") {
        "x86"
    } else {
        "x64"
    };
    let path = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../apps/Rise.Player.App/Native")
        .join(architecture)
        .join("libmpv-2.dll");
    if path.is_file() {
        return Some(path);
    }
    eprintln!("skipped: no libmpv at {}", path.display());
    None
}

struct Stage {
    folder: PathBuf,
    player: Player,
    events: Receiver<PlayerEvent>,
}

impl Stage {
    fn new(name: &str, settings: &Settings) -> Option<Self> {
        let library = library()?;
        let folder = std::env::temp_dir().join(format!("rise-mpv-{name}-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("folder");
        let (sender, events) = channel();
        let options = BTreeMap::from([
            ("vo".to_owned(), "null".to_owned()),
            ("ao".to_owned(), "null".to_owned()),
        ]);
        let settings = Settings {
            options,
            volume: 80,
            loudness_log: Some(folder.join("loudness.txt")),
            ..settings.clone()
        };
        let player = Player::open(&library, &settings, move |event| {
            let _ = sender.send(event);
        })
        .expect("player");
        Some(Self {
            folder,
            player,
            events,
        })
    }

    fn song(&self, name: &str, seconds: f64, loudness: f64) -> String {
        let path = self.folder.join(name);
        write_song(&path, seconds, loudness);
        path.to_string_lossy().into_owned()
    }

    fn event(&self) -> PlayerEvent {
        self.events.recv_timeout(PATIENCE).expect("an event")
    }

    fn quiet_for(&self, time: Duration) {
        assert_eq!(self.events.recv_timeout(time).ok(), None);
    }

    fn until(&self, what: &str, is_so: impl Fn(&Player) -> bool) {
        let started = Instant::now();
        while !is_so(&self.player) {
            assert!(
                started.elapsed() < PATIENCE,
                "never happened: {what}, at {:?}",
                self.player.state()
            );
            std::thread::sleep(Duration::from_millis(10));
        }
    }

    fn number(&self, name: &str) -> f64 {
        self.player.mpv().number(name).unwrap_or(f64::NAN)
    }
}

impl Drop for Stage {
    fn drop(&mut self) {
        self.player.close();
        let _ = std::fs::remove_dir_all(&self.folder);
    }
}

fn write_song(path: &Path, seconds: f64, loudness: f64) {
    const RATE: u32 = 44_100;
    let frames = (seconds * f64::from(RATE)) as u32;
    let size = frames * 4;
    let mut file = Vec::with_capacity(44 + size as usize);
    file.extend(b"RIFF");
    file.extend((36 + size).to_le_bytes());
    file.extend(b"WAVEfmt ");
    file.extend(16u32.to_le_bytes());
    file.extend(1u16.to_le_bytes());
    file.extend(2u16.to_le_bytes());
    file.extend(RATE.to_le_bytes());
    file.extend((RATE * 4).to_le_bytes());
    file.extend(4u16.to_le_bytes());
    file.extend(16u16.to_le_bytes());
    file.extend(b"data");
    file.extend(size.to_le_bytes());
    for frame in 0..frames {
        let wave = (f64::from(frame) * 997.0 * TAU / f64::from(RATE)).sin();
        let sample = ((wave * loudness * 32767.0) as i16).to_le_bytes();
        file.extend(sample);
        file.extend(sample);
    }
    std::fs::write(path, file).expect("song");
}

fn request(path: &str) -> LoadRequest {
    LoadRequest {
        path: path.to_owned(),
        ..LoadRequest::default()
    }
}

fn next(path: &str) -> Option<NextSong> {
    Some(NextSong {
        path: path.to_owned(),
        direct: None,
    })
}

fn advanced(path: &str) -> PlayerEvent {
    PlayerEvent::Advanced {
        path: path.to_owned(),
    }
}

#[test]
fn a_song_opens_plays_seeks_and_ends() {
    let Some(stage) = Stage::new("one", &Settings::default()) else {
        return;
    };
    let song = stage.song("One.wav", 3.0, 0.2);
    let loaded = stage
        .player
        .load(&LoadRequest {
            position_ms: 1000,
            paused: true,
            ..request(&song)
        })
        .expect("opened");
    assert_eq!((loaded.features.audio, loaded.features.video), (1, 0));
    assert!(loaded.features.seekable);
    assert_eq!(loaded.metadata.media_title, "One.wav");
    assert_eq!(loaded.metadata.tracks, ["audio: pcm_s16le"]);
    assert_eq!(stage.player.tracks().len(), 1);

    stage.until("the start position", |player| {
        player.state().position_ms == 1000
    });
    let state = stage.player.state();
    assert!(!state.playing);
    assert_eq!(state.duration_ms, 3000);

    stage.player.seek(2500).expect("seek");
    stage.player.toggle_pause().expect("resume");
    assert!(stage.player.state().playing);
    assert_eq!(stage.event(), PlayerEvent::Completed);
    assert!(!stage.player.state().playing);

    // Play after the end starts it over.
    stage.player.toggle_pause().expect("again");
    stage.until("playing again", |player| {
        let state = player.state();
        state.playing && state.position_ms > 0
    });
    stage.player.stop().expect("stop");
    stage.until("stopped", |player| !player.state().playing);
    stage.quiet_for(Duration::from_millis(200));
}

#[test]
fn what_is_playing_can_be_read() {
    let Some(stage) = Stage::new("read", &Settings::default()) else {
        return;
    };
    let song = stage.song("Read.wav", 30.0, 0.2);
    let asked = Asked {
        path: song.clone(),
        position_ms: 5_000,
        paused: true,
        ..Asked::default()
    };
    let opened = stage.player.open_item(asked).expect("opened");
    assert_eq!((opened.path, opened.is_video), (song.clone(), false));
    assert_eq!(opened.title, "Read.wav");
    assert_eq!(opened.loaded.features.audio, 1);
    let readings = stage.player.readings(false);
    assert_eq!((readings.speed, readings.muted), (Some(1.0), false));
    assert!(readings.subtitle.is_empty());
    assert_eq!(stage.player.video_aspect(), 0.0);
    assert!(stage.player.cover(&song).is_none());
}

#[test]
fn a_file_is_let_go_of_to_be_written_to() {
    let Some(stage) = Stage::new("letting-go", &Settings::default()) else {
        return;
    };
    let player = &stage.player;
    let path = stage.song("Held.wav", 30.0, 0.2);
    let asked = Asked {
        path: path.clone(),
        paused: true,
        position_ms: 5_000,
        ..Asked::default()
    };
    player.open_item(asked).expect("opened");
    // Right after it was sent somewhere, mpv itself does not say where that is.
    let is_at = |ms: i64| (ms - 100..ms + 200).contains(&player.state().position_ms);
    player.seek(20_000).expect("seek");
    assert!(is_at(20_000), "{:?}", player.state());
    player.seek(5_000).expect("seek back");
    assert!(is_at(5_000), "{:?}", player.state());
    assert_eq!(player.let_go(&["C:/other.wav".to_owned()]), Ok(None));

    let held = player.let_go(&[path.to_uppercase()]).expect("let go");
    let held = held.expect("it was open");
    assert_eq!((held.path.as_str(), held.paused), (path.as_str(), true));
    assert!((4_900..5_200).contains(&held.position_ms), "{held:?}");
    // Nothing holds the file any more, and nothing is open.
    std::fs::remove_file(&path).expect("free");
    assert_eq!(player.let_go(&[path]), Ok(None));
}

#[test]
fn the_listener_changes_how_an_item_plays() {
    let Some(stage) = Stage::new("controls", &Settings::default()) else {
        return;
    };
    let player = &stage.player;
    let asked = Asked {
        path: stage.song("Controls.wav", 30.0, 0.2),
        paused: true,
        ..Asked::default()
    };
    player.open_item(asked).expect("opened");
    let text = |name: &str| player.mpv().text(name);
    let number = |name: &str| player.mpv().number(name);

    player.set_speed(1.25).expect("speed");
    assert_eq!(number("speed"), Some(1.25));
    let keeps = player.toggle_pitch().expect("pitch");
    assert_eq!(player.readings(false).keeps_pitch, keeps);
    assert_eq!(player.toggle_pitch(), Ok(!keeps));
    player.set_repeats(true).expect("repeat");
    assert_eq!(text("loop-file"), "inf");
    player.set_muted(true).expect("mute");
    assert!(player.is_muted());

    assert_eq!(player.choose_track(TrackUse::Audio, Some(9)), Ok(false));
    assert_eq!(player.choose_track(TrackUse::Subtitles, Some(1)), Ok(false));
    assert_eq!(player.choose_track(TrackUse::Audio, Some(1)), Ok(true));
    assert_eq!(player.choose_track(TrackUse::Audio, None), Ok(true));
    assert_eq!(text("aid"), "no");
    player.set_delay(TrackUse::Subtitles, -0.25).expect("delay");
    assert_eq!(player.delay(TrackUse::Subtitles), -0.25);
    assert_eq!(player.delay(TrackUse::Audio), 0.0);
    player.clear_loop().expect("loop");
    player.follow_subtitles().expect("subtitles");

    player.set_hardware_decoding(true).expect("decoder");
    assert_eq!(text("hwdec"), "auto-copy");
    player.set_fit(Fit::Fill).expect("fit");
    assert_eq!(
        (number("panscan"), text("keepaspect")),
        (Some(1.0), "yes".into())
    );
    let ahead = View::front(Layout::Full);
    player
        .look_around(Some(ahead), "mpv360.glsl")
        .expect("look");
    assert_eq!(text("keepaspect"), "no");
    assert!(text("glsl-shaders").contains("mpv360"));
    player.look_around(None, "mpv360.glsl").expect("look");
    assert_eq!(
        (text("keepaspect"), text("glsl-shaders")),
        ("yes".into(), String::new())
    );

    assert!(player.is_quality_automatic());
    let limit = QualityLimit::default();
    let chosen = Chosen {
        track: 1,
        lines: 720,
    };
    player.choose_quality(Some(chosen), limit).expect("quality");
    assert!(!player.is_quality_automatic());
    player.choose_quality(None, limit).expect("quality");
    assert!(player.is_quality_automatic());

    // What is not told apart from before is left as it is.
    let mut look = VideoLook::default();
    player.mpv().set_property("deband", "yes").expect("deband");
    player.set_video_look(&look).expect("look");
    assert_eq!(text("deband"), "yes");
    look.deband = true;
    look.deinterlace = true;
    player.set_video_look(&look).expect("look");
    assert!(text("vf").contains("yadif"), "{}", text("vf"));
    player.set_video_look(&VideoLook::default()).expect("look");
    assert_eq!((text("deband").as_str(), text("vf").as_str()), ("no", ""));
}

#[test]
fn a_shell_never_waits_to_know_where_it_is() {
    let Some(stage) = Stage::new("soon", &Settings::default()) else {
        return;
    };
    let song = stage.song("Long.wav", 30.0, 0.2);
    let paused = LoadRequest {
        paused: true,
        ..request(&song)
    };
    let player = &stage.player;
    player.load(&paused).expect("opened");
    assert_eq!(player.now().duration_ms, 30_000, "known once it is open");
    for to in [5_000, 10_000, 20_000] {
        player.seek_soon(to);
        assert_eq!(player.now().position_ms, to);
    }
    stage.until("the last place", |player| {
        player.state().position_ms == 20_000 && player.now().position_ms == 20_000
    });
    // It was meant for what was open then.
    player.seek_soon(25_000);
    player.begin_open();
    player.load(&paused).expect("opened again");
    std::thread::sleep(Duration::from_millis(200));
    assert_eq!(player.state().position_ms, 0);
    player.toggle_pause().expect("resume");
    stage.until("moving", |player| player.now().position_ms > 300);
    assert!(player.now().playing);
}

#[test]
fn what_cannot_play_is_reported_and_the_player_goes_on() {
    let Some(stage) = Stage::new("broken", &Settings::default()) else {
        return;
    };
    let broken = stage.folder.join("Broken.mp3");
    std::fs::write(&broken, "no sound at all").expect("file");
    let error = stage
        .player
        .load(&request(&broken.to_string_lossy()))
        .expect_err("not a song");
    assert!(matches!(error, LoadError::Failed(_)), "{error:?}");
    let song = stage.song("Fine.wav", 1.0, 0.2);
    stage.player.load(&request(&song)).expect("opened");
    assert_eq!(stage.event(), PlayerEvent::Completed);
}

#[test]
fn only_the_newest_load_counts() {
    let Some(stage) = Stage::new("newest", &Settings::default()) else {
        return;
    };
    // An address where nothing ever answers.
    let silent = std::net::TcpListener::bind("127.0.0.1:0").expect("port");
    let address = format!("http://{}/song", silent.local_addr().expect("address"));
    let song = stage.song("Song.wav", 5.0, 0.2);
    let slow = LoadRequest {
        kind: Kind::Stream,
        ..request(&address)
    };
    std::thread::scope(|scope| {
        let waiting = scope.spawn(|| stage.player.load(&slow));
        std::thread::sleep(Duration::from_millis(300));
        stage.player.load(&request(&song)).expect("opened");
        assert_eq!(waiting.join().expect("load"), Err(LoadError::Superseded));
    });
    assert!(stage.player.state().playing);

    std::thread::scope(|scope| {
        let waiting = scope.spawn(|| stage.player.load(&slow));
        std::thread::sleep(Duration::from_millis(300));
        stage.player.cancel_load();
        assert_eq!(waiting.join().expect("load"), Err(LoadError::Superseded));
        let waiting = scope.spawn(|| stage.player.load(&slow));
        std::thread::sleep(Duration::from_millis(300));
        stage.player.close();
        assert_eq!(waiting.join().expect("load"), Err(LoadError::Closed));
    });
    stage.quiet_for(Duration::from_millis(100));
}

#[test]
fn songs_follow_on_without_a_gap() {
    let Some(stage) = Stage::new("gapless", &Settings::default()) else {
        return;
    };
    let songs = ["A.wav", "B.wav", "C.wav", "D.wav"].map(|name| stage.song(name, 1.0, 0.2));
    stage.player.load(&request(&songs[0])).expect("opened");
    // What is next may change at any time, and only the last answer counts.
    stage.player.set_next(next(&songs[3]));
    stage.player.set_next(None);
    stage.player.set_next(next(&songs[1]));
    assert_eq!(stage.event(), advanced(&songs[1]));
    stage.player.set_next(Some(NextSong {
        path: "https://music.youtube.com/watch?v=x".to_owned(),
        direct: Some(Direct {
            url: songs[2].clone(),
            user_agent: Some("A, browser=1".to_owned()),
        }),
    }));
    assert_eq!(
        stage.event(),
        advanced("https://music.youtube.com/watch?v=x")
    );
    // Taken back again: this song ends and nothing follows.
    stage.player.set_next(next(&songs[3]));
    stage.player.set_next(None);
    assert_eq!(stage.event(), PlayerEvent::Completed);
    stage.quiet_for(Duration::from_millis(300));
}

#[test]
fn a_song_that_is_ready_opens_when_asked_for() {
    let Some(stage) = Stage::new("ready", &Settings::default()) else {
        return;
    };
    let songs = ["A.wav", "B.wav", "Gone.wav"].map(|name| stage.song(name, 1.5, 0.2));
    stage.player.load(&request(&songs[0])).expect("opened");
    stage.player.set_next(next(&songs[1]));
    let loaded = stage.player.load(&request(&songs[1])).expect("opened");
    assert_eq!(loaded.metadata.media_title, "B.wav");
    // The one that follows disappears meanwhile: the shell is asked to go on.
    std::fs::write(&songs[2], "gone").expect("spoilt");
    stage.player.set_next(next(&songs[2]));
    assert_eq!(stage.event(), PlayerEvent::Completed);
    stage.quiet_for(Duration::from_millis(1200));
}

#[test]
fn an_address_that_is_refused_is_looked_up_again() {
    let Some(stage) = Stage::new("refused", &Settings::default()) else {
        return;
    };
    let song = stage.song("A.wav", 1.0, 0.2);
    let mut with_direct = request(&song);
    with_direct.direct = Some(Direct {
        url: format!("{song}.gone"),
        user_agent: None,
    });
    let loaded = stage.player.load(&with_direct).expect("opened");
    assert!(loaded.direct_problem.is_some());
    assert_eq!(loaded.metadata.media_title, "A.wav");
    assert_eq!(stage.event(), PlayerEvent::Completed);
    let loaded = stage.player.load(&request(&song)).expect("opened");
    assert_eq!(loaded.direct_problem, None);
    with_direct.path = format!("{song}.gone");
    assert!(matches!(
        stage.player.load(&with_direct),
        Err(LoadError::Failed(_))
    ));
}

#[test]
fn a_video_gets_what_its_size_needs() {
    let Some(stage) = Stage::new("threads", &Settings::default()) else {
        return;
    };
    let cores = std::thread::available_parallelism().map_or(1, usize::from);
    for (size, wanted, chroma) in [
        ("640x360", 2, ""),
        ("3840x2160", 4, "bilinear"),
        ("1920x1080", 2, ""),
    ] {
        let video = format!("av://lavfi:testsrc2=size={size}:rate=30:duration=1");
        stage.player.load(&request(&video)).expect("opened");
        let threads = stage.player.mpv().text("vd-lavc-threads");
        assert_eq!(threads, wanted.min(cores).to_string(), "{size}");
        assert_eq!(stage.player.mpv().text("cscale"), chroma, "{size}");
    }
}

#[test]
fn songs_fade_into_each_other() {
    let settings = Settings {
        crossfade_seconds: 1,
        ..Settings::default()
    };
    let Some(stage) = Stage::new("crossfade", &settings) else {
        return;
    };
    let songs = ["A.wav", "B.wav"].map(|name| stage.song(name, 4.0, 0.2));
    stage.player.load(&request(&songs[0])).expect("opened");
    stage.player.set_next(next(&songs[1]));
    stage.until("faded in", |_| (stage.number("volume") - 80.0).abs() < 0.5);
    stage.until("fading out", |player| {
        player.state().position_ms > 3300 && stage.number("volume") < 60.0
    });
    assert_eq!(stage.event(), advanced(&songs[1]));
    let state = stage.player.state();
    assert!(
        (500..2500).contains(&state.position_ms),
        "goes on where the fade was: {state:?}"
    );
    stage.until("full volume", |_| {
        (stage.number("volume") - 80.0).abs() < 0.5
    });
    // Nothing comes after it, so it fades out and ends.
    assert_eq!(stage.event(), PlayerEvent::Completed);
}

#[test]
fn seeking_back_or_pausing_undoes_a_fade_out() {
    let settings = Settings {
        crossfade_seconds: 1,
        ..Settings::default()
    };
    let Some(stage) = Stage::new("undo", &settings) else {
        return;
    };
    let songs = ["A.wav", "B.wav"].map(|name| stage.song(name, 4.0, 0.2));
    stage.player.load(&request(&songs[0])).expect("opened");
    stage.until("faded in", |_| (stage.number("volume") - 80.0).abs() < 0.5);
    for has_next in [false, true] {
        stage
            .player
            .set_next(has_next.then(|| next(&songs[1])).flatten());
        stage.player.seek(2700).expect("seek");
        stage.until("fading out", |player| {
            player.state().position_ms > 3000 && stage.number("volume") < 70.0
        });
        stage.player.seek(1500).expect("seek");
        assert!((stage.number("volume") - 80.0).abs() < 0.5);
    }
    stage.until("fading out", |player| {
        player.state().position_ms > 3000 && stage.number("volume") < 70.0
    });
    stage.player.toggle_pause().expect("pause");
    assert!((stage.number("volume") - 80.0).abs() < 0.5);
    stage.quiet_for(Duration::from_millis(1200));
    stage.player.toggle_pause().expect("resume");
    assert_eq!(stage.event(), advanced(&songs[1]));
}

#[test]
fn the_volume_keeps_to_its_limits() {
    let Some(stage) = Stage::new("volume", &Settings::default()) else {
        return;
    };
    let player = &stage.player;
    let set = |percent| {
        player.set_volume(percent).expect("volume");
        (player.volume(), stage.number("volume") as i32)
    };
    assert_eq!(set(150), (100, 100));
    player.set_volume_boost(50).expect("boost");
    assert_eq!(set(150), (150, 150));
    player.set_volume_boost(0).expect("boost");
    assert_eq!(player.volume(), 100);
    assert_eq!(set(-5), (0, 0));
}

#[test]
fn quiet_songs_are_brought_up_to_the_others() {
    let settings = Settings {
        smart_volume: true,
        ..Settings::default()
    };
    let Some(stage) = Stage::new("smart", &settings) else {
        return;
    };
    let gain = || stage.number("replaygain-fallback");
    // About -22 and -16 LUFS; the target is -14.
    let songs = [("A.wav", 0.08), ("B.wav", 0.16)].map(|(name, l)| stage.song(name, 4.0, l));
    stage.player.load(&request(&songs[0])).expect("opened");
    stage.player.set_next(next(&songs[1]));
    stage.until("its own gain", |_| gain() > 7.0 && gain() < 9.1);
    assert_eq!(stage.event(), advanced(&songs[1]));
    stage.until("the next one's gain", |_| gain() > 1.0 && gain() < 3.0);
    stage.player.set_smart_volume(false).expect("off");
    assert!(gain().abs() < 0.01);

    // Kept for the next time the app runs.
    let library = library().expect("libmpv");
    let meter = Arc::new(LoudnessMeter::new(
        &library,
        &stage.folder.join("loudness.txt"),
    ));
    assert!(meter.known_gain(&songs[0]).is_some_and(|gain| gain > 7.0));
    std::fs::write(&songs[0], "another song").expect("changed");
    assert_eq!(meter.known_gain(&songs[0]), None);
}

#[test]
fn a_file_is_converted_whole_or_not_at_all() {
    let Some(library) = library() else {
        return;
    };
    let folder = std::env::temp_dir().join(format!("rise-convert-{}", std::process::id()));
    std::fs::create_dir_all(&folder).expect("folder");
    let files = || std::fs::read_dir(&folder).expect("list").count();
    let sound = Conversion {
        source: "av://lavfi:sine=duration=3".into(),
        destination: folder.join("a.flac").to_string_lossy().into_owned(),
        container: "flac".into(),
        audio_codec: "flac".into(),
        video_codec: None,
        is_lossless: true,
        quality: 0,
        kbps: 0,
        deinterlace: false,
    };
    let cancelled = sound.run(&library, |_| false);
    assert_eq!(cancelled, Err(ConvertError::Cancelled));
    assert_eq!(files(), 0);

    sound.run(&library, |_| true).expect("convert");
    let bytes = std::fs::read(&sound.destination).expect("file");
    assert!(bytes.starts_with(b"fLaC") && bytes.len() > 10_000);
    assert_eq!(files(), 1);

    let missing = Conversion {
        source: folder.join("missing.mp3").to_string_lossy().into_owned(),
        ..sound
    };
    let failed = missing.run(&library, |_| true);
    assert!(matches!(failed, Err(ConvertError::Failed(_))), "{failed:?}");
    assert_eq!(files(), 1);
    let _ = std::fs::remove_dir_all(&folder);
}

/// A DVD with a menu, a red film of 14 seconds and a green extra of 11.
fn disc(menu: bool) -> LoadRequest {
    let path = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/two-titles.iso");
    LoadRequest {
        kind: Kind::Disc,
        url: Some("dvd://".to_owned()),
        device: Some(path.to_owned()),
        disc_menu: menu,
        ..request(path)
    }
}

/// Opens the disc, unless this libmpv cannot play it. Distributions often leave discs out.
fn open_disc(stage: &Stage, menu: bool) -> bool {
    let protocols = stage.player.mpv().text("protocol-list");
    let commands = stage.player.mpv().text("command-list");
    if !protocols.contains("dvd") || !commands.contains("discnav") {
        eprintln!("skipped: this libmpv has no disc menus");
        return false;
    }
    let loaded = stage.player.load(&disc(menu)).expect("opened");
    assert_eq!(loaded.metadata.title, "Two Titles");
    true
}

fn plays_title(number: u32) -> impl Fn(&Player) -> bool {
    move |player| {
        let title = player.disc().expect("a disc").title;
        title == Some(number) && player.state().position_ms > 0
    }
}

fn shows_menu(player: &Player) -> bool {
    player.disc().expect("a disc").in_menu
}

/// mpv drops keys and clicks while it still tells the time of the title before, which is longer.
fn shows_a_picture_of_the_menu(player: &Player) -> bool {
    let state = player.state();
    state.duration_ms < 10_000 && state.position_ms > 200
}

#[test]
fn a_disc_starts_with_its_film_and_goes_to_others() {
    let Some(stage) = Stage::new("disc", &Settings::default()) else {
        return;
    };
    let player = &stage.player;
    if !open_disc(&stage, false) {
        return;
    }
    stage.until("the film", plays_title(1));
    let disc = player.disc().expect("a disc");
    let titles: Vec<_> = disc
        .titles
        .iter()
        .map(|t| (t.number, t.duration_ms))
        .collect();
    assert_eq!(titles, [(1, 14_000), (2, 11_000)]);
    assert!(disc.has_menu);
    assert_eq!(player.state().duration_ms, 14_000);
    assert_eq!(player.chapters(14_000.0).len(), 2);

    // A shorter one is not as long as the one before.
    player.play_title(2).expect("title");
    stage.until("the extra", plays_title(2));
    assert_eq!(player.state().duration_ms, 11_000);

    player.open_disc_menu().expect("menu");
    stage.until("the menu", shows_menu);
    assert!(!player.state().seekable);

    // The title that was chosen does not stay chosen.
    player.load(&crate::disc(false)).expect("opened");
    stage.until("the film", plays_title(1));

    let song = stage.song("One.wav", 1.0, 0.2);
    player.load(&request(&song)).expect("opened");
    assert_eq!(player.disc(), None);
}

#[test]
fn the_menu_of_a_disc_takes_keys_and_clicks() {
    let Some(stage) = Stage::new("menu", &Settings::default()) else {
        return;
    };
    let player = &stage.player;
    if !open_disc(&stage, true) {
        return;
    }
    stage.until("the menu", shows_menu);
    stage.until("a picture", shows_a_picture_of_the_menu);
    player.press_in_disc_menu("down").expect("key");
    // What is chosen plays, even when the menu was paused.
    player.toggle_pause().expect("pause");
    player.press_in_disc_menu("select").expect("key");
    stage.until("the extra", plays_title(2));

    player.open_disc_menu().expect("menu");
    stage.until("the menu", shows_menu);
    stage.until("a picture", shows_a_picture_of_the_menu);
    // Beside the picture, then on the first button.
    player.point_in_disc_menu(-0.2, 0.25, true).expect("click");
    assert!(shows_menu(player));
    player.point_in_disc_menu(0.4, 0.25, true).expect("click");
    stage.until("the film", plays_title(1));

    // The film leads back to the menu. mpv drops a seek while it still tells the time of the menu.
    stage.until("the film's own time", |player| {
        let state = player.state();
        state.duration_ms > 10_000 && state.position_ms > 0
    });
    player.seek(13_000).expect("seek");
    stage.until("the menu again", shows_menu);
    // The disc goes on, so nothing tells the shell to open what follows it.
    let mut events = stage.events.try_iter();
    assert!(events.all(|event| matches!(event, PlayerEvent::VideoSize { .. })));
}
