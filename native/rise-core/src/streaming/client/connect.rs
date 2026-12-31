//! The listener's other Spotify devices. Spotify tells its own web player over a channel which
//! devices there are and what the active one plays, and takes orders for it; so it does here. While
//! another device plays, the app shows and controls that one as it does Soloist.

use std::collections::HashMap;
use std::sync::Arc;
use std::time::{Duration, Instant};

use rsa::rand_core::{OsRng, RngCore};
use serde::Serialize;
use serde_json::{json, Value};

use super::details::TrackDetails;
use super::net::Request;
use super::soloist::{Song, DEVICE_NAME};
use super::spotify::as_web_player;
use super::web_player::PlayerEvent;
use super::Client;
use crate::playback::elsewhere::LONGEST_QUEUE;
use crate::streaming::model::Provider;
use crate::streaming::spotify::{catalog, is_episode, playable_id};
use crate::tasks::lock;

/// For a device that was silent when it was first heard of.
const USUAL_VOLUME: i64 = 50;
const DEALER: &str = "wss://dealer.spotify.com/";
const CONNECT: &str = "https://spclient.wg.spotify.com/connect-state/v1";
const CLUSTER: &str = "hm://connect-state/v1/cluster";
const PING: &str = r#"{"type":"ping"}"#;
const PING_EVERY_MS: u64 = 30_000;
/// How long to wait before the channel is opened again, by how often that failed.
const RETRY_MS: [u64; 4] = [1_000, 5_000, 20_000, 60_000];
/// A phone whose Spotify sleeps only wakes at the first request, and does what the next one says.
const WAKES_MS: u64 = 900;
const LOOK_EVERY_MS: u64 = 100;
const MOST_ASKS: usize = 7;
/// Songs that are added one after the other are sent together.
const QUEUE_RESTS_MS: u64 = 400;
const QUEUE_TAKEN_MS: u64 = 2_500;
/// How long Spotify may take to say what comes after a song that was put on elsewhere.
const QUEUE_PATIENCE_MS: u64 = 2_000;
/// How Spotify counts the volume.
const LOUDEST: i64 = 65_535;
/// What Spotify says of the volume just after it was changed here can be older than that.
const VOLUME_SETTLES: Duration = Duration::from_secs(2);
/// Picking a song goes to the other device while that plays, or did a moment ago.
const JUST_NOW: Duration = Duration::from_secs(10);

/// What the shell does with the channel.
#[derive(Clone, PartialEq, Eq)]
pub enum ChannelOrder {
    /// Open a `WebSocket` to `url` instead of the one there is, and send `ping` this often. What
    /// is said there goes to [`Client::channel_said`], and that it ended by itself or could not be
    /// opened to [`Client::channel_lost`].
    Open {
        url: String,
        ping: &'static str,
        ping_every_ms: u64,
    },
    Close,
}

// The address has the access token in it, and debug text ends up in logs.
impl std::fmt::Debug for ChannelOrder {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(match self {
            Self::Open { .. } => "Open",
            Self::Close => "Close",
        })
    }
}

/// A device of the listener's that Spotify can play on.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SpotifyDevice {
    pub id: String,
    pub name: String,
    /// In lower case, such as `smartphone`, `computer`, `speaker` or `tv`.
    pub kind: String,
    /// The one that plays, or would.
    pub is_active: bool,
    /// This computer.
    pub is_here: bool,
    /// From 0 to 100. `None` for one whose volume can only be changed on itself, as iPhones are.
    pub volume: Option<i64>,
}

#[derive(Debug, Default)]
pub(super) struct Connect {
    /// Wanted while Soloist runs.
    is_wanted: bool,
    /// Counts the channels, so that a wait for an earlier one knows it is over.
    channel: u64,
    failures: usize,
    /// What Spotify calls the channel, once it is open.
    connection: Option<String>,
    /// What this calls itself. It is not shown among the devices.
    me: String,
    devices: Vec<SpotifyDevice>,
    /// Counts what was heard of the other device, so that only the latest is shown.
    heard: u64,
    /// The other device that plays.
    pub(super) remote: Option<String>,
    /// What Spotify has after the song that plays, without what it adds by itself.
    theirs: Vec<String>,
    /// What it played before, as it says it. A queue that is sent without this takes it away.
    played: Vec<Value>,
    /// The song that `theirs` comes after, as the app knows it.
    theirs_of: String,
    /// Spotify has had the app's queue for this song, so a change since is the listener's.
    is_queue_same: bool,
    /// Counts the queues to send, as only the latest is still wanted.
    queues: u64,
    /// When it was last heard playing.
    pub(super) remote_ran: Option<Instant>,
    /// The listener picked the device in the app, so it is used even while nothing plays.
    pub(super) is_picked: bool,
    /// The volume it has yet to be told of. A slider gives more of them than Spotify takes.
    volume: Option<i64>,
    is_telling_volume: bool,
    /// Counts the switches to another device, as only the latest is still wanted.
    switches: u64,
    volume_set: Option<Instant>,
    /// What the volume was before it was turned to nothing.
    volume_before: Option<i64>,
}

impl Connect {
    pub(super) fn is_open(&self) -> bool {
        self.connection.is_some()
    }

    /// Whether a song that is picked now belongs on the other device.
    pub(super) fn keeps_remote(&self, is_playing: bool) -> bool {
        let ran = self.remote_ran.is_some_and(|at| at.elapsed() < JUST_NOW);
        self.remote.is_some() && (is_playing || ran || self.is_picked)
    }
}

fn devices_in(cluster: &Value) -> Vec<SpotifyDevice> {
    let active = cluster["active_device_id"].as_str().unwrap_or_default();
    let all = cluster["devices"].as_object().into_iter().flatten();
    let mut devices: Vec<SpotifyDevice> = all
        .filter(|(_, device)| {
            device["can_play"] != false && device["capabilities"]["hidden"] != true
        })
        .map(|(id, device)| {
            let name = device["name"].as_str().unwrap_or_default().to_owned();
            let kind = device["device_type"].as_str().unwrap_or_default();
            SpotifyDevice {
                id: id.clone(),
                is_here: name == DEVICE_NAME,
                kind: kind.to_ascii_lowercase(),
                is_active: id == active,
                volume: (device["capabilities"]["disable_volume"] != true)
                    .then(|| (number(&device["volume"]) * 100 + LOUDEST / 2) / LOUDEST),
                name,
            }
        })
        .collect();
    devices.sort_by(|a, b| {
        let key = |d: &SpotifyDevice| (!d.is_here, d.name.to_lowercase());
        key(a).cmp(&key(b))
    });
    devices
}

/// Spotify writes these numbers as text.
fn number(value: &Value) -> i64 {
    value
        .as_i64()
        .or_else(|| value.as_str()?.parse().ok())
        .unwrap_or(0)
}

/// The songs after the one that plays, but for those that Spotify adds by itself.
fn queue_in(cluster: &Value, asked: impl Fn(&str) -> String) -> Vec<String> {
    let player = &cluster["player_state"];
    // A song played by itself comes again after the queue. That is not part of the queue.
    let is_one_song = player["context_uri"]
        .as_str()
        .is_some_and(|uri| playable_id(uri).is_some());
    let playing = &player["track"]["uri"];
    player["next_tracks"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|track| {
            track["provider"] != "context" || !(is_one_song || track["uri"] == *playing)
        })
        .filter(|track| track["provider"] != "autoplay" && track["metadata"]["hidden"] != "true")
        .filter_map(|track| track["uri"].as_str())
        .filter(|uri| playable_id(uri).is_some())
        .map(asked)
        .collect()
}

/// Whether Spotify's queue is the app's, of which it only gets the start.
fn is_queue_of(theirs: &[String], ours: &[String]) -> bool {
    let start = ours.len().min(LONGEST_QUEUE);
    ours.starts_with(theirs) && theirs.len() >= start.min(LONGEST_QUEUE / 2)
}

/// What a device plays.
struct Playing {
    song: Song,
    position: i64,
    status: &'static str,
    at: Instant,
}

impl Playing {
    fn of(cluster: &Value) -> Option<Self> {
        let player = &cluster["player_state"];
        let track = &player["track"];
        let uri = track["uri"].as_str().filter(|uri| !uri.is_empty())?;
        let more = &track["metadata"];
        let text = |name: &str| more[name].as_str().unwrap_or_default().to_owned();
        let duration = number(&player["duration"]);
        let runs = player["is_playing"] == true && player["is_paused"] != true;
        let is_buffering = player["is_buffering"] == true;
        let mut position = number(&player["position_as_of_timestamp"]);
        if runs && !is_buffering {
            // Both are by Spotify's clock.
            let age = number(&cluster["server_timestamp_ms"]) - number(&player["timestamp"]);
            position += age.max(0);
        }
        if duration > 0 {
            position = position.min(duration);
        }
        let picture = ["image_large_url", "image_url"]
            .iter()
            .find_map(|name| more[*name].as_str())
            .and_then(|url| url.strip_prefix("spotify:image:"));
        Some(Self {
            song: Song {
                uri: uri.to_owned(),
                title: text("title"),
                artist: text("artist_name"),
                album: text("album_title"),
                artwork: picture.map(|id| format!("https://i.scdn.co/image/{id}")),
                duration,
            },
            position,
            status: match (runs, is_buffering) {
                (false, _) => "paused",
                (true, true) => "buffering",
                (true, false) => "playing",
            },
            at: Instant::now(),
        })
    }

    fn position_now(&self) -> i64 {
        let gone = i64::try_from(self.at.elapsed().as_millis()).unwrap_or(0);
        self.position + if self.status == "playing" { gone } else { 0 }
    }
}

/// The answer of the query for a song.
fn song_in(json: &[u8]) -> Option<Song> {
    let answer: Value = serde_json::from_slice(json).ok()?;
    let track = &answer["data"]["trackUnion"];
    let title = track["name"].as_str().filter(|name| !name.is_empty())?;
    let artists = ["firstArtist", "otherArtists", "artists"];
    let artists = artists
        .iter()
        .flat_map(|list| track[*list]["items"].as_array().into_iter().flatten());
    let artists: Vec<&str> = artists
        .filter_map(|artist| artist["profile"]["name"].as_str())
        .collect();
    let album = &track["albumOfTrack"];
    let covers = album["coverArt"]["sources"].as_array();
    let cover = covers
        .into_iter()
        .flatten()
        .max_by_key(|cover| cover["width"].as_i64());
    Some(Song {
        title: title.to_owned(),
        artist: artists.join(", "),
        album: album["name"].as_str().unwrap_or_default().to_owned(),
        artwork: cover
            .and_then(|cover| cover["url"].as_str())
            .map(str::to_owned),
        duration: number(&track["duration"]["totalMilliseconds"]),
        ..Song::default()
    })
}

/// An order for Soloist, as another device takes it. `None` for what only Soloist needs.
fn for_remote(command: &Value) -> Option<Value> {
    let uri = &command["uri"];
    Some(match command["command"].as_str()? {
        "play" if uri.is_string() => json!({
            "endpoint": "play",
            "context": {
                "uri": uri,
                "url": format!("context://{}", uri.as_str().unwrap_or_default()),
            },
            "play_origin": { "feature_identifier": "harmony", "feature_version": "open" },
            "options": {
                "license": "on-demand",
                "skip_to": { "track_index": 0 },
                "player_options_override": {
                    "shuffling_context": false,
                    "repeating_context": false,
                    "repeating_track": false,
                },
            },
        }),
        "play" => json!({ "endpoint": "resume" }),
        "pause" => json!({ "endpoint": "pause" }),
        "skip_next" => json!({ "endpoint": "skip_next" }),
        "seek" => json!({ "endpoint": "seek_to", "value": command["position_ms"] }),
        "add_to_queue" => json!({
            "endpoint": "add_to_queue",
            "track": { "uri": uri, "metadata": { "is_queued": "true" }, "provider": "queue" },
        }),
        _ => return None,
    })
}

impl Client {
    /// Listens for as long as Soloist runs.
    pub(super) fn open_connect(self: &Arc<Self>) {
        {
            let mut state = lock(&self.soloist.0);
            if std::mem::replace(&mut state.connect.is_wanted, true) {
                return;
            }
            if state.connect.me.is_empty() {
                let mut bytes = [0; 20];
                OsRng.fill_bytes(&mut bytes);
                let id: String = bytes.iter().map(|byte| format!("{byte:02x}")).collect();
                state.connect.me = format!("hobs_{id}");
            }
        }
        self.open_channel();
    }

    pub(super) fn close_connect(&self) {
        let was_wanted = {
            let mut state = lock(&self.soloist.0);
            let me = std::mem::take(&mut state.connect.me);
            let (was_wanted, channel) = (state.connect.is_wanted, state.connect.channel);
            state.connect = Connect {
                me,
                channel: channel + 1,
                ..Connect::default()
            };
            was_wanted
        };
        if was_wanted {
            self.shell().channel_order(&ChannelOrder::Close);
            self.tell_devices();
        }
    }

    fn open_channel(self: &Arc<Self>) {
        let Some(session) = self.usable(Provider::Spotify) else {
            // The sign-in is about to be renewed.
            self.retry_channel();
            return;
        };
        {
            let mut state = lock(&self.soloist.0);
            state.connect.channel += 1;
            state.connect.connection = None;
        }
        let token = crate::text::encode_component(&session.access_token);
        self.shell().channel_order(&ChannelOrder::Open {
            url: format!("{DEALER}?access_token={token}"),
            ping: PING,
            ping_every_ms: PING_EVERY_MS,
        });
    }

    fn retry_channel(self: &Arc<Self>) {
        let (channel, wait) = {
            let mut state = lock(&self.soloist.0);
            let connect = &mut state.connect;
            if !connect.is_wanted {
                return;
            }
            connect.connection = None;
            connect.channel += 1;
            let wait = RETRY_MS[connect.failures.min(RETRY_MS.len() - 1)];
            connect.failures += 1;
            (connect.channel, wait)
        };
        self.in_background(Provider::Spotify, move |client| async move {
            client.net.pause(wait).await;
            let is_wanted = {
                let state = lock(&client.soloist.0);
                state.connect.is_wanted && state.connect.channel == channel
            };
            if is_wanted {
                client.open_channel();
            }
        });
    }

    /// The channel ended by itself, or could not be opened.
    pub fn channel_lost(self: &Arc<Self>) {
        // What plays is still shown as it was. The next channel starts with how things are then.
        self.retry_channel();
    }

    /// Something was said on the channel.
    pub fn channel_said(self: &Arc<Self>, message: &Value) {
        if let Some(connection) = message["headers"]["Spotify-Connection-Id"].as_str() {
            {
                let mut state = lock(&self.soloist.0);
                if !state.connect.is_wanted {
                    return;
                }
                state.connect.connection = Some(connection.to_owned());
            }
            self.in_background(Provider::Spotify, |client| async move {
                client.enter_connect().await;
            });
        } else if message["uri"].as_str() == Some(CLUSTER) {
            let changes = message["payloads"].as_array().into_iter().flatten();
            // Only how things are in the end matters.
            if let Some(change) = changes.last() {
                self.take_cluster(&change["cluster"]);
            }
        }
    }

    /// Spotify only tells of the devices to one of them, so this becomes one that cannot play and
    /// is not shown.
    async fn enter_connect(self: &Arc<Self>) {
        let me = lock(&self.soloist.0).connect.me.clone();
        let body = json!({
            "member_type": "CONNECT_STATE",
            "device": { "device_info": { "capabilities": {
                "can_be_player": false, "hidden": true, "needs_full_player_state": true,
            } } },
        });
        let answer = self
            .ask_connect(true, &format!("devices/{me}"), &body)
            .await
            .and_then(|json| serde_json::from_slice(&json).ok());
        if let Some(cluster) = answer {
            lock(&self.soloist.0).connect.failures = 0;
            self.take_cluster(&cluster);
        } else {
            self.net.log("Spotify did not tell of the other devices.");
            self.shell().channel_order(&ChannelOrder::Close);
            self.retry_channel();
        }
    }

    async fn ask_connect(&self, is_put: bool, path: &str, body: &Value) -> Option<Vec<u8>> {
        let session = self.usable(Provider::Spotify)?;
        let connection = lock(&self.soloist.0).connect.connection.clone()?;
        let url = format!("{CONNECT}/{path}");
        let mut request = Request::post(url, "application/json", body.to_string().into_bytes())
            .header("X-Spotify-Connection-Id", connection);
        if is_put {
            request.method = Some("PUT".into());
        }
        let request = as_web_player(request, &session);
        self.net.authorized(&session, request).await.ok().flatten()
    }

    fn take_cluster(self: &Arc<Self>, cluster: &Value) {
        enum At {
            Here,
            Nowhere,
            Elsewhere,
        }
        let mut devices = devices_in(cluster);
        let player = &cluster["player_state"];
        let upcoming = player["next_tracks"].as_array().into_iter().flatten();
        let releases: Vec<(&str, &str)> = std::iter::once(&player["track"])
            .chain(upcoming)
            .filter_map(|track| {
                let played = track["uri"].as_str()?;
                let asked = track["metadata"]["requested_uri"].as_str()?;
                (played != asked).then_some((played, asked))
            })
            .collect();
        let (at, has_changed) = {
            let mut state = lock(&self.soloist.0);
            if !state.connect.is_wanted {
                return;
            }
            let at = match devices.iter().find(|device| device.is_active) {
                Some(device) if device.is_here => At::Here,
                Some(device) => {
                    // A song is on its way to this computer, which Spotify has yet to say.
                    if state.is_opening_here() {
                        return;
                    }
                    state.connect.remote = Some(device.id.clone());
                    state.is_inactive = true;
                    At::Elsewhere
                }
                None => At::Nowhere,
            };
            for (played, asked) in releases {
                state.note_release(played, asked);
            }
            state.connect.heard += 1;
            let asked = |uri: &str| {
                let asked = state.asked_as.get(uri);
                asked.cloned().unwrap_or_else(|| uri.to_owned())
            };
            let theirs = queue_in(cluster, asked);
            let theirs_of = player["track"]["uri"].as_str().map(asked);
            state.connect.theirs = theirs;
            let played = player["prev_tracks"].as_array();
            state.connect.played = played.cloned().unwrap_or_default();
            state.connect.theirs_of = theirs_of.unwrap_or_default();
            let set = state.connect.volume_set;
            if set.is_some_and(|at| at.elapsed() < VOLUME_SETTLES) {
                for device in devices.iter_mut().filter(|device| device.is_active) {
                    let before = state.connect.devices.iter().find(|d| d.id == device.id);
                    device.volume = before.map_or(device.volume, |before| before.volume);
                }
            }
            let has_changed = state.connect.devices != devices;
            state.connect.devices = devices;
            (at, has_changed)
        };
        match at {
            At::Here => {
                self.on_soloist_device(true);
                if let Some(played) = player["track"]["uri"].as_str() {
                    self.show_release_here(played);
                }
            }
            At::Nowhere => self.leave_remote(),
            At::Elsewhere => {
                if let Some(playing) = Playing::of(cluster) {
                    self.follow_remote(playing);
                }
            }
        }
        if has_changed {
            self.tell_devices();
        }
        self.compare_queues();
    }

    /// The app has these songs after the one that plays. Spotify gets them too, so that its other
    /// apps show the same and any device can go on with them.
    pub fn set_spotify_queue(self: &Arc<Self>, songs: Vec<String>) {
        {
            let mut state = lock(&self.soloist.0);
            if state.upcoming == songs {
                return;
            }
            // A change further on than Spotify's part of the queue is none to it.
            let start = |queue: &[String]| queue[..queue.len().min(LONGEST_QUEUE)].to_vec();
            state.connect.is_queue_same &= start(&state.upcoming) == start(&songs);
            state.upcoming = songs;
        }
        self.send_spotify_queue();
    }

    pub(super) fn send_spotify_queue(self: &Arc<Self>) {
        let turn = {
            let mut state = lock(&self.soloist.0);
            state.connect.queues += 1;
            state.connect.queues
        };
        self.in_background(Provider::Spotify, move |client| async move {
            for wait in [QUEUE_RESTS_MS, QUEUE_TAKEN_MS, QUEUE_TAKEN_MS] {
                client.net.pause(wait).await;
                client.compare_queues();
                let Some((path, body)) = client.queue_to_send(turn) else {
                    return;
                };
                if client.ask_connect(false, &path, &body).await.is_none() {
                    client.net.log("Spotify did not take the queue.");
                }
            }
        });
    }

    fn queue_to_send(&self, turn: u64) -> Option<(String, Value)> {
        let state = lock(&self.soloist.0);
        let connect = &state.connect;
        if connect.queues != turn || connect.is_queue_same || !state.is_settled() {
            return None;
        }
        let to = connect.devices.iter().find(|device| device.is_active)?;
        // Spotify knows the entries of a queue by their uid: when those are the same in the same
        // order, it takes the queue for the one it has. So a song keeps its own wherever it goes.
        let mut seen: HashMap<&str, usize> = HashMap::new();
        let songs: Vec<Value> = state
            .upcoming
            .iter()
            .take(LONGEST_QUEUE)
            .map(|uri| {
                let times = seen.entry(uri).or_default();
                *times += 1;
                let id = uri.rsplit(':').next().unwrap_or_default();
                json!({
                    "uri": uri,
                    "uid": format!("{id}-{times}"),
                    "metadata": { "is_queued": "true" },
                    "provider": "queue",
                })
            })
            .collect();
        let path = format!("player/command/from/{}/to/{}", connect.me, to.id);
        let command =
            json!({ "endpoint": "set_queue", "next_tracks": songs, "prev_tracks": connect.played });
        Some((path, json!({ "command": command })))
    }

    /// Sees whether Spotify has the app's queue. When it had, and has another one now, the listener
    /// changed it in one of Spotify's apps.
    fn compare_queues(&self) {
        let is_theirs = {
            let mut state = lock(&self.soloist.0);
            if !state.is_settled() || state.connect.theirs_of != state.song.uri {
                return;
            }
            if is_queue_of(&state.connect.theirs, &state.upcoming) {
                state.connect.is_queue_same = true;
                state.on_queue_taken();
                return;
            }
            std::mem::take(&mut state.connect.is_queue_same)
        };
        if is_theirs {
            self.shell()
                .player_event(Provider::Spotify, &PlayerEvent::Queue);
        }
    }

    /// What Spotify has after the song at `path`, once it has said so. The app's queue is to be
    /// this from here on.
    pub async fn spotify_queue(self: &Arc<Self>, path: &str) -> Option<Vec<String>> {
        for _ in 0..=QUEUE_PATIENCE_MS / LOOK_EVERY_MS {
            {
                let mut state = lock(&self.soloist.0);
                if state.connect.theirs_of == path {
                    let theirs = state.connect.theirs.clone();
                    state.upcoming.clone_from(&theirs);
                    state.connect.is_queue_same = true;
                    state.on_queue_taken();
                    return Some(theirs);
                }
            }
            self.net.pause(LOOK_EVERY_MS).await;
        }
        None
    }

    /// What a Spotify song is called and where its cover is, looked up when nobody has said it yet.
    pub async fn spotify_details(self: &Arc<Self>, path: &str) -> Option<TrackDetails> {
        let is_whole = |known: TrackDetails| {
            !known.title.is_empty() && known.artwork_url.is_some_and(|url| !url.is_empty())
        };
        if !self.track_details(path).is_some_and(is_whole) {
            self.find_spotify_cover(path).await;
        }
        self.track_details(path)
    }

    fn tell_devices(&self) {
        self.shell()
            .player_event(Provider::Spotify, &PlayerEvent::Devices);
    }

    /// The other device has let go of the music, and no other took it.
    fn leave_remote(&self) {
        let had_remote = {
            let mut state = lock(&self.soloist.0);
            state.connect.is_picked = false;
            state.connect.remote.take().is_some()
        };
        if had_remote {
            self.on_soloist_away();
        }
    }

    /// Shows what the other device plays, once it is known what the song is called.
    fn follow_remote(self: &Arc<Self>, mut playing: Playing) {
        // Its details are those of the release that plays, as Spotify's own apps show them.
        let uri = playing.song.uri.clone();
        let (known, heard) = {
            let state = lock(&self.soloist.0);
            let is_shown = match &state.release {
                Some(release) => *release == uri,
                None => state.song.uri == uri,
            };
            let known = (is_shown && !state.song.title.is_empty()).then(|| Song {
                uri: uri.clone(),
                ..state.song.clone()
            });
            (known, state.connect.heard)
        };
        let is_named = !playing.song.title.is_empty() && !playing.song.artist.is_empty();
        let known = known.or_else(|| {
            let details = self.track_details(&uri)?;
            (!details.title.is_empty()).then(|| Song {
                title: details.title,
                artist: details.artist,
                album: details.album,
                artwork: details.artwork_url,
                ..Song::default()
            })
        });
        if let Some(known) = known {
            playing.song.fill_from(known);
        }
        let is_named = is_named || !playing.song.title.is_empty();
        if !is_named {
            self.in_background(Provider::Spotify, move |client| async move {
                if let Some(found) = client.spotify_song(&uri).await {
                    playing.song.fill_from(found);
                }
                if lock(&client.soloist.0).connect.heard == heard {
                    client.show_remote(playing);
                }
            });
            return;
        }
        self.show_remote(playing);
    }

    /// Soloist names the song it was asked for, even when it plays another release of it. Spotify's
    /// other apps show the one that plays, so it is shown here too.
    fn show_release_here(self: &Arc<Self>, played: &str) {
        {
            let state = lock(&self.soloist.0);
            let is_ours = state.asked_as.get(played) == Some(&state.song.uri);
            if !is_ours || state.release.as_deref() == Some(played) {
                return;
            }
        }
        let played = played.to_owned();
        if let Some(known) = self.track_details(&played) {
            self.take_release(&played, known);
            return;
        }
        self.in_background(Provider::Spotify, move |client| async move {
            let Some(found) = client.spotify_song(&played).await else {
                return;
            };
            let details = TrackDetails {
                title: found.title,
                artist: found.artist,
                album: found.album,
                artwork_url: found.artwork,
                duration: found.duration,
                ..TrackDetails::default()
            };
            client.set_track_details(&played, details.clone());
            client.take_release(&played, details);
        });
    }

    fn take_release(&self, played: &str, details: TrackDetails) {
        {
            let mut state = lock(&self.soloist.0);
            if state.asked_as.get(played) != Some(&state.song.uri) || details.title.is_empty() {
                return;
            }
            state.release = Some(played.to_owned());
            state.song.title = details.title;
            state.song.artist = details.artist;
            state.song.album = details.album;
            state.song.artwork = details.artwork_url;
        }
        self.tell_release();
    }

    /// Where the cover of a song is that nobody has said it of.
    pub(super) async fn find_spotify_cover(self: &Arc<Self>, path: &str) -> Option<String> {
        let here = {
            let state = lock(&self.soloist.0);
            (state.song.uri == path).then(|| state.song.clone())
        };
        let mut song = here.unwrap_or_default();
        if song.artwork.is_none() {
            if let Some(found) = self.spotify_song(path).await {
                song.fill_from(found);
            }
        }
        if song.title.is_empty() && song.artwork.is_none() {
            return None;
        }
        let cover = song.artwork.clone();
        let mut details = self.track_details(path).unwrap_or_default();
        if cover.is_some() {
            details.artwork_url.clone_from(&cover);
        }
        if details.title.is_empty() {
            details.title = song.title;
            details.artist = song.artist;
            details.album = song.album;
            details.duration = song.duration;
        }
        self.set_track_details(path, details);
        cover
    }

    /// What a song is called, from the listener's sign-in, or else from the page anyone can see.
    async fn spotify_song(self: &Arc<Self>, uri: &str) -> Option<Song> {
        playable_id(uri)?;
        if let Some(song) = self.signed_in_song(uri).await {
            return Some(song);
        }
        let public = self.public_song(uri).await;
        // Without a word of it, a queue without names could not be explained.
        self.net.log(format!(
            "Spotify did not say what {uri} is called{}; its public page {}.",
            if self.usable(Provider::Spotify).is_none() {
                ", as the sign-in has run out"
            } else {
                ""
            },
            if public.is_some() {
                "did"
            } else {
                "did not either"
            }
        ));
        public.map(|track| Song {
            uri: uri.to_owned(),
            title: track.title,
            artist: track.artist,
            album: track.album,
            artwork: track.artwork_url,
            duration: track.duration,
        })
    }

    async fn signed_in_song(self: &Arc<Self>, uri: &str) -> Option<Song> {
        let session = self.usable(Provider::Spotify)?;
        let variables = json!({ "uri": uri });
        if is_episode(uri) {
            let query = "getEpisodeOrChapter";
            let json = self.spotify_or_none(&session, query, variables).await?;
            let episode = catalog::parse_episode(&json)?;
            return Some(Song {
                title: episode.title,
                artist: episode.subtitle,
                album: episode.album,
                artwork: episode.artwork_url,
                duration: episode.duration,
                ..Song::default()
            });
        }
        let json = self.spotify_or_none(&session, "getTrack", variables).await;
        song_in(&json?)
    }

    fn show_remote(self: &Arc<Self>, playing: Playing) {
        {
            let mut state = lock(&self.soloist.0);
            if state.connect.remote.is_none() {
                return;
            }
            if playing.status == "playing" || state.is_playing() {
                state.connect.remote_ran = Some(Instant::now());
            }
        }
        let position = json!({ "position_ms": playing.position_now() });
        let status = playing.status;
        self.on_soloist_song(playing.song);
        self.on_soloist_position(&position, Some(status));
    }

    /// Has the other device do what Soloist is asked to while this computer plays.
    pub(super) fn tell_remote(self: &Arc<Self>, to: &str, command: &Value) {
        let (me, heard) = {
            let state = lock(&self.soloist.0);
            (state.connect.me.clone(), state.connect.heard)
        };
        let Some(order) = for_remote(command) else {
            return;
        };
        let path = format!("player/command/from/{me}/to/{to}");
        let body = json!({ "command": order });
        let plays = command["uri"]
            .as_str()
            .filter(|_| command["command"] == "play");
        let plays = plays.map(str::to_owned);
        // These come to the same when they are done twice.
        let can_repeat = matches!(command["command"].as_str(), Some("play" | "pause" | "seek"));
        self.in_background(Provider::Spotify, move |client| async move {
            let is_done = client.ask_connect(false, &path, &body).await.is_some();
            if is_done && can_repeat {
                client.repeat_if_unheard(path, body, heard);
            }
            if let Some(uri) = plays {
                client.on_remote_play(&uri, is_done);
            } else if !is_done {
                client.net.log("The other Spotify device did not answer.");
            }
        });
    }

    /// Asks once more when the device has not said anything since, as it was asleep.
    fn repeat_if_unheard(self: &Arc<Self>, path: String, body: Value, heard: u64) {
        self.in_background(Provider::Spotify, move |client| async move {
            client.net.pause(WAKES_MS).await;
            if lock(&client.soloist.0).connect.heard == heard {
                client.ask_connect(false, &path, &body).await;
            }
        });
    }

    /// Turns the other device that plays to nothing, or back to what it was. Gives its volume now, or
    /// `None` when it does not have one.
    pub fn toggle_spotify_mute(self: &Arc<Self>) -> Option<i64> {
        let volume = {
            let state = lock(&self.soloist.0);
            let connect = &state.connect;
            let device = connect.devices.iter().find(|device| device.is_active);
            match device.filter(|device| !device.is_here)?.volume? {
                0 => connect.volume_before.unwrap_or(USUAL_VOLUME),
                _ => 0,
            }
        };
        self.set_spotify_volume(volume);
        Some(volume)
    }

    /// Changes the volume, from 0 to 100, of the other device that plays.
    pub fn set_spotify_volume(self: &Arc<Self>, volume: i64) {
        let volume = volume.clamp(0, 100);
        {
            let mut state = lock(&self.soloist.0);
            let connect = &mut state.connect;
            let Some(device) = connect.devices.iter_mut().find(|d| d.is_active) else {
                return;
            };
            let Some(known) = device.volume.filter(|_| !device.is_here) else {
                return;
            };
            if known == volume {
                return;
            }
            if volume == 0 {
                connect.volume_before = Some(known);
            }
            device.volume = Some(volume);
            connect.volume = Some(volume);
            connect.volume_set = Some(Instant::now());
            if std::mem::replace(&mut connect.is_telling_volume, true) {
                return;
            }
        }
        self.in_background(Provider::Spotify, |client| async move {
            loop {
                let (path, volume) = {
                    let mut state = lock(&client.soloist.0);
                    let connect = &mut state.connect;
                    let (Some(volume), Some(to)) = (connect.volume.take(), &connect.remote) else {
                        connect.is_telling_volume = false;
                        return;
                    };
                    let path = format!("connect/volume/from/{}/to/{to}", connect.me);
                    (path, volume)
                };
                let body = json!({ "volume": volume * LOUDEST / 100 });
                if client.ask_connect(true, &path, &body).await.is_none() {
                    client
                        .net
                        .log("The other Spotify device did not take the volume.");
                }
            }
        });
    }

    pub fn spotify_devices(&self) -> Vec<SpotifyDevice> {
        lock(&self.soloist.0).connect.devices.clone()
    }

    /// Moves what plays to another device, or back to this computer, where it goes on as it was.
    /// False when it did not get there.
    pub async fn play_spotify_on(self: &Arc<Self>, id: &str) -> bool {
        let (path, switch) = {
            let mut state = lock(&self.soloist.0);
            let connect = &mut state.connect;
            if !connect.devices.iter().any(|device| device.id == id) {
                return false;
            }
            connect.switches += 1;
            let path = format!("connect/transfer/from/{}/to/{id}", connect.me);
            (path, connect.switches)
        };
        let body = json!({ "transfer_options": { "restore_paused": "restore" } });
        for ask in 0..MOST_ASKS {
            if self.has_switched(id, switch) {
                return true;
            }
            // Spotify answers that it is done whether or not the device takes it.
            if self.ask_connect(false, &path, &body).await.is_none() && ask > 0 {
                // The channel may be gone, or the device. This finds out which devices there are.
                self.enter_connect().await;
            }
            for _ in 0..WAKES_MS / LOOK_EVERY_MS {
                if self.has_switched(id, switch) {
                    return true;
                }
                self.net.pause(LOOK_EVERY_MS).await;
            }
        }
        // It can have got there without this having been told.
        self.enter_connect().await;
        let is_there = self.has_switched(id, switch);
        if !is_there {
            self.net.log("The Spotify device did not take what plays.");
        }
        is_there
    }

    /// Whether the device plays now, or another one has been picked since.
    fn has_switched(&self, id: &str, switch: u64) -> bool {
        let mut state = lock(&self.soloist.0);
        let connect = &mut state.connect;
        if connect.switches != switch {
            return true;
        }
        let device = connect.devices.iter().find(|device| device.id == id);
        let Some(device) = device.filter(|device| device.is_active) else {
            return false;
        };
        connect.is_picked = !device.is_here;
        true
    }
}
