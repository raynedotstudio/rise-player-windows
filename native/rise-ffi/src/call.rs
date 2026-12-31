//! One export for the core's stateless rules. Each is a pure function of a few small arguments
//! and, for the parsers, the response a service sent; a shell reaches it by name, so adding one
//! takes a line here and no new symbol. Objects with state, and anything called many times a
//! second, have exports of their own.
//!
//! Names are `area.function`. Arguments cross as one JSON object, whose members are named in
//! the table in [`dispatch`]; a parser's input crosses as bytes, so a large response is not
//! escaped and parsed twice.

use std::ffi::c_char;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{LazyLock, Mutex};
use std::time::{SystemTime, UNIX_EPOCH};

use rise_core::colour::{self, Colour};
use rise_core::convert;
use rise_core::extensions::services;
use rise_core::imaging::BgraImage;
use rise_core::library::hub::main_genre;
use rise_core::library::service::new_folders;
use rise_core::library::{groups, HubKind};
use rise_core::lyrics::settings::{weight_name, Settings as LyricsSettings};
use rise_core::lyrics::{self, Sheet};
use rise_core::media::cover::keep_cover;
use rise_core::media::{details, formats, source, spherical};
use rise_core::picture_cache::PictureCache;
use rise_core::playback::conductor::Engine;
use rise_core::playback::{
    actions, chapters, edits, equaliser, opening, options, playing, plugins, sphere, transport,
};
use rise_core::settings::area::Area;
use rise_core::settings::{changed, performance, search, shortcuts, sidebar, spec, start_page};
use rise_core::streaming::apple::{itunes, link};
use rise_core::streaming::client::{is_fresh, services_to_show, Tab};
use rise_core::streaming::{albums, cards, covers, discography, item_ref, quality, search_page};
use rise_core::transport::TransportLayout;
use rise_core::visualiser::catalogue;
use rise_core::visualiser::look::Look;
use rise_core::visualiser::presets::Presets;
use rise_core::visualiser::shelf::Shelf;
use rise_core::visualiser::tweaks::{self, Changed};
use rise_core::{
    cd_metadata, cd_rip, devices, files, notices, pictures, text, visualiser, window, CoreError,
    CoreResult,
};
use rise_desktop::shell;
use rise_system::devices as connected;
use rise_system::devices::apple::{self, documents};
use rise_system::devices::files as portable;
use rise_system::{accent, dropped, folders, fonts, launch, region, web, window_morph};
use serde::de::DeserializeOwned;
use serde_json::{json, Map, Value};

use crate::abi::{
    bytes_arg, guard, json_arg, json_buffer, lock, str_arg, write_out, FfiError, FfiResult,
    RiseBuffer, RiseStatus,
};
use crate::{desktop, devices as watched, firmware};

/// Calls the function named `method` with the members of the JSON object `args`, and writes its
/// result as JSON. `body` is what a parser reads; other functions ignore it. An unknown method or a
/// missing argument is `InvalidArgument`; a body that a strict parser cannot read is `Parse`.
///
/// # Safety
/// `method` and `args` must be valid string arguments; `body` readable for `body_len` bytes (null
/// is allowed when it is 0); `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_call(
    method: *const c_char,
    args: *const c_char,
    body: *const u8,
    body_len: usize,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let method = unsafe { str_arg(method, "method") }?;
        // SAFETY: caller contract.
        let args = Args(unsafe { json_arg(args, "args") }?);
        // SAFETY: caller contract.
        let body = unsafe { bytes_arg(body, body_len, "body") }?;
        let result = dispatch(method, &args, body)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, result, "out") }
    })
}

pub(crate) struct Args(pub(crate) Map<String, Value>);

impl Args {
    pub(crate) fn text(&self, name: &str) -> FfiResult<&str> {
        self.0
            .get(name)
            .and_then(Value::as_str)
            .ok_or_else(|| FfiError::invalid(format!("`{name}` must be a string")))
    }

    /// An argument of any type; one left out reads as null.
    pub(crate) fn get<T: DeserializeOwned>(&self, name: &str) -> FfiResult<T> {
        T::deserialize(self.0.get(name).unwrap_or(&Value::Null))
            .map_err(|e| FfiError::invalid(format!("`{name}` is not valid for this call: {e}")))
    }
}

fn folder_of(args: &Args) -> FfiResult<&Path> {
    args.text("folder").map(Path::new)
}

/// The settings with the number of the weight they name.
fn shown_settings(settings: &LyricsSettings) -> Value {
    let mut members = json!(settings);
    members["weight"] = settings.weight().into();
    members
}

/// The `method` an extension asks for.
pub(crate) fn open_method(args: &Args) -> FfiResult<&str> {
    let method = args.text("method")?;
    if services::is_open(method) {
        Ok(method)
    } else {
        Err(FfiError::invalid(format!(
            "`{method}` is not for extensions"
        )))
    }
}

/// The `args` an extension gives; there may be none.
pub(crate) fn open_args(args: &Args) -> FfiResult<Args> {
    Ok(Args(args.get::<Option<_>>("args")?.unwrap_or_default()))
}

/// A number that no other call of this program gets, nor another program at the same time.
fn unique() -> String {
    static NUMBER: AtomicU32 = AtomicU32::new(1);
    let number = NUMBER.fetch_add(1, Ordering::Relaxed);
    let now = SystemTime::now().duration_since(UNIX_EPOCH);
    format!("{:x}-{number}", now.unwrap_or_default().as_nanos())
}

static LOOK: LazyLock<Mutex<Look>> = LazyLock::new(Mutex::default);

fn presets(args: &Args) -> FfiResult<Presets> {
    let (data, program) = (args.text("data")?, args.text("program")?);
    Presets::open(Path::new(data), Path::new(program)).map_err(presets_lost)
}

fn presets_lost(error: std::io::Error) -> FfiError {
    CoreError::Refused(format!("the presets cannot be reached: {error}")).into()
}

/// A body that is text. Anything that is not UTF-8 in it is replaced.
fn text_of(body: &[u8]) -> std::borrow::Cow<'_, str> {
    String::from_utf8_lossy(body)
}

fn picture_cache() -> PictureCache {
    PictureCache::new(&folders::data(), &folders::passing())
}

/// Runs a method. The names in quotes after a method are its arguments.
#[allow(clippy::too_many_lines)] // A flat table: one line for each method.
fn dispatch(method: &str, args: &Args, body: &[u8]) -> FfiResult<RiseBuffer> {
    let a = args;
    match method {
        // Colours, as `0xRRGGBB`. This is the accent of the song that plays, whose cover is the body.
        // The question `pictureColour` has those of other pictures.
        "colour.ofPlaying" => json_buffer(&pictures::playing_accent(body)),
        "colour.pageColours" => json_buffer(&colour::page_colours(
            a.get::<Colour>("colour")?.0,
            a.get("lightTheme")?,
            a.get::<Option<_>>("tone")?.unwrap_or_default(),
        )),
        "colour.isLight" => json_buffer(&colour::is_light(a.get::<Colour>("colour")?.0)),
        "colour.barTint" => json_buffer(&Colour(colour::bar_tint(
            a.get::<Option<Colour>>("colour")?.map(|c| c.0),
            a.get("lightTheme")?,
            a.get::<Option<_>>("tone")?.unwrap_or_default(),
        ))),
        // The colour the user chose for the whole computer, and its shades. Null when there is none.
        "colour.systemAccent" => {
            let chosen = accent::chosen();
            json_buffer(&chosen.map(|(base, shades)| json!({"base": base, "shades": shades})))
        }
        "colour.accentShades" => json_buffer(&colour::accent_shades(a.get::<Colour>("colour")?.0)),

        // Albums and artists.
        "albums.baseTitle" => json_buffer(&albums::base_title(a.text("title")?)),
        "albums.isSameAlbum" => {
            json_buffer(&albums::is_same_album(a.text("first")?, a.text("second")?))
        }
        "albums.preferFullest" => json_buffer(&albums::prefer_fullest_editions(a.get("albums")?)),
        "albums.shareAnArtist" => json_buffer(&albums::share_an_artist(
            a.text("first")?,
            a.text("second")?,
        )),

        "albums.notOwned" => json_buffer(&albums::not_owned(
            &a.get::<Vec<_>>("found")?,
            &a.get::<Vec<_>>("owned")?,
            a.get("kind")?,
        )),
        "artists.biography" => json_buffer(&text::styled(a.text("html")?)),

        // Queue paths. What one is comes from `rise_media_source`, as it is asked for often.
        "media.filesIn" => json_buffer(&formats::media_files_in(Path::new(a.text("folder")?))?),
        // Of what was dropped on the player: what to play, what to add to the queue, and which folders
        // hold a film.
        "media.droppedToPlay" => json_buffer(&dropped::to_play(&a.get::<Vec<_>>("paths")?)),
        "media.droppedToQueue" => json_buffer(&dropped::to_queue(&a.get::<Vec<_>>("paths")?)),
        "media.filmsIn" => json_buffer(&dropped::films_in(&a.get::<Vec<_>>("folders")?)),
        "media.displayName" => json_buffer(&source::display_name(a.text("path")?)),
        // In the bits of `source::from`.
        "media.placeOf" => json_buffer(&source::place_of(a.text("path")?)),
        // Whether all of `paths` can.
        "media.canKeep" => json_buffer(
            &a.get::<Vec<String>>("paths")?
                .iter()
                .all(|p| source::can_keep(p)),
        ),
        "media.canSuggest" => json_buffer(
            &a.get::<Vec<String>>("paths")?
                .iter()
                .all(|p| source::can_suggest(p)),
        ),
        "media.isServiceMusic" => json_buffer(&source::is_service_music(a.text("path")?)),
        // The file of its cover, kept in `folder`; null when it has none.
        "media.cover" => json_buffer(&keep_cover(a.text("path")?, Path::new(a.text("folder")?))?),
        "media.publicLink" => json_buffer(&source::public_link(a.text("path")?)),
        "media.validateStream" => {
            #[derive(serde::Serialize)]
            struct Address {
                address: Option<String>,
                problem: Option<source::StreamProblem>,
            }
            let checked = source::validate_stream(a.text("address")?);
            json_buffer(&Address {
                problem: checked.as_ref().err().copied(),
                address: checked.ok(),
            })
        }
        "disc.read" => json_buffer(&source::disc_of(a.text("address")?)),
        "disc.address" => json_buffer(&source::disc_address(
            a.text("scheme")?,
            a.text("device")?,
            a.get("track")?,
        )),
        "disc.driveName" => json_buffer(&source::drive_name(a.text("name")?)),

        // Apple Music.
        "apple.parseLink" => json_buffer(&link::Link::parse(a.text("url")?)),
        "itunes.songOf" => json_buffer(&itunes::song_of(a.text("path")?)),

        // The app's window turning into its small one, and back.
        "windowMorph.begin" => json_buffer(&window_morph::begin(a.get("window")?, a.get("hero")?)),
        "windowMorph.go" => {
            window_morph::go(a.get("hero")?);
            json_buffer(&Value::Null)
        }
        "windowMorph.arrive" => {
            window_morph::arrive(a.get("hero")?);
            json_buffer(&Value::Null)
        }
        "windowMorph.finish" => {
            window_morph::finish();
            json_buffer(&Value::Null)
        }
        // What a browser that shares the players' folder has to be started with.
        "browser.arguments" => json_buffer(&web::arguments()),

        // Any service.
        "streaming.exploreTabs" => json_buffer(&Tab::of(&a.get::<Vec<_>>("shown")?)),
        // `chosen` is null for all of them.
        "streaming.servicesToShow" => json_buffer(&services_to_show(
            a.get("chosen")?,
            &a.get::<Vec<_>>("signedIn")?,
        )),
        // How long ago a page was read, in `ageMs`; null when it was not.
        "streaming.isFresh" => json_buffer(&is_fresh(a.get("ageMs")?)),
        "streaming.plays" => json_buffer(&cards::plays(&a.get("item")?)),
        "streaming.menu" => json_buffer(&if a.get("isRow")? {
            cards::row_menu(a.get("kind")?)
        } else {
            cards::menu(a.get("kind")?, a.get("provider")?)
        }),
        "streaming.coverOfSize" => json_buffer(&covers::of_size(a.text("url")?, a.get("pixels")?)),
        // The page of each song of the album or playlist at `page`; null for one that has none.
        "streaming.songPages" => {
            let page = a.text("page")?;
            let songs: Vec<item_ref::SongIds> = a.get("songs")?;
            let pages = songs.iter().map(|song| item_ref::song_page(song, page));
            json_buffer(&pages.collect::<Vec<_>>())
        }
        "streaming.parseItemRef" => json_buffer(&item_ref::parse(a.text("pathOrUrl")?)),

        // Discographies.
        "discography.place" => {
            #[derive(serde::Serialize)]
            struct Placement {
                albums: Vec<discography::PlacedAlbum>,
                placed: Vec<usize>,
            }
            let mut placed = a.get("placed")?;
            let albums = discography::place(
                &a.get::<Vec<_>>("owned")?,
                &a.get::<Vec<_>>("releases")?,
                &mut placed,
                a.get("withRest")?,
            );
            json_buffer(&Placement {
                albums,
                placed: placed.into_iter().collect(),
            })
        }
        "discography.mergeSongs" => json_buffer(&discography::merge_songs(
            &a.get::<Vec<_>>("owned")?,
            &a.get::<Vec<_>>("albums")?,
        )),

        // The place of the best of the `candidates` for the `query`; null when there are none.
        "search.top" => json_buffer(&search_page::top(
            a.text("query")?,
            &a.get::<Vec<_>>("candidates")?,
        )),
        "search.sections" => json_buffer(&search_page::sections(
            a.get("filter")?,
            &a.get::<Vec<_>>("library")?,
            &a.get::<Vec<_>>("online")?,
        )),
        "library.group" => json_buffer(&groups::build(
            &a.get::<Vec<_>>("rows")?,
            a.get("by")?,
            a.get("kind")?,
            a.get("descending")?,
        )),
        // By title, with the letters to jump to: `{groups, letters}`.
        "library.groupByTitle" => {
            let is_down = a.get("descending")?;
            let titles: Vec<_> = a.get("rows")?;
            let groups = groups::build(&titles, groups::GroupBy::Title, HubKind::Songs, is_down);
            let letters = groups::letters(&groups, is_down);
            json_buffer(&json!({ "groups": groups, "letters": letters }))
        }
        "library.startsDescending" => json_buffer(
            &a.get::<groups::GroupBy>("by")?
                .starts_descending(a.get("sort")?, a.get("descending")?),
        ),
        "library.afterSort" => json_buffer(&a.get::<groups::Grouping>("grouping")?.after_sort(
            a.get("before")?,
            a.get("sort")?,
            a.get("descending")?,
        )),
        "library.byName" => json_buffer(&groups::by_name(
            &a.get::<Vec<_>>("names")?,
            &a.get::<Vec<_>>("first")?,
            a.get("descending")?,
        )),
        "library.byAlbum" => json_buffer(&groups::by_album(&a.get::<Vec<_>>("songs")?)),
        "library.usualFilters" => json_buffer(&groups::usual_filters(a.get("kind")?)),
        "library.lengths" => json_buffer(&groups::lengths(a.get("kind")?)),
        "library.sourceFilter" => json_buffer(
            &a.get::<groups::SourceFilter>("chosen")?
                .in_force(&a.get::<Vec<_>>("services")?),
        ),
        // One genre for each song.
        "library.mainGenre" => json_buffer(&main_genre(&a.get::<Vec<_>>("genres")?)),
        "library.newFolders" => {
            json_buffer(&new_folders(&a.get::<Vec<_>>("known")?, a.get("picked")?))
        }

        // The queue: each takes the playing `order` and the `current` position.
        // A line for a log of the app's.
        "log.append" => {
            let file = Path::new(a.text("file")?);
            rise_system::log::append(file, a.text("message")?)
                .map_err(|error| CoreError::io(file, error))?;
            json_buffer(&Value::Null)
        }
        // Where the pressed key is among those of the extensions' menu items, some of which have none.
        "shortcuts.extensionWith" => json_buffer(&shortcuts::extension_with(
            a.text("pressed")?,
            &a.get::<Vec<_>>("keys")?,
        )),
        "notices.shown" => json_buffer(&notices::shown(&a.get("news")?)),
        "window.pausesMinimised" => json_buffer(&window::pauses_minimised(
            a.text("when")?,
            a.get("isVideo")?,
        )),
        "window.sizeForVideo" => json_buffer(&window::size_for_video(
            a.text("when")?,
            a.get("isFirst")?,
            a.get("video")?,
            a.get("room")?,
            a.get("frame")?,
        )),
        "queue.playNext" => json_buffer(&edits::play_next(&order(a)?, current(a)?, &picked(a)?)),
        "queue.playLast" => json_buffer(&edits::play_last(&order(a)?, current(a)?, &picked(a)?)),
        "queue.moveBefore" => json_buffer(&edits::move_before(
            &order(a)?,
            current(a)?,
            &picked(a)?,
            a.get("before")?,
        )),
        "queue.nudge" => json_buffer(&edits::nudge(
            &order(a)?,
            current(a)?,
            a.get("track")?,
            a.get("offset")?,
        )),
        "queue.remove" => json_buffer(&edits::remove(&order(a)?, current(a)?, &picked(a)?)),
        "queue.clearUpNext" => json_buffer(&edits::clear_up_next(&order(a)?, current(a)?)),
        "queue.clearPlayed" => json_buffer(&edits::clear_played(&order(a)?, current(a)?)),
        "queue.removeDuplicates" => json_buffer(&edits::remove_duplicates(
            &order(a)?,
            current(a)?,
            &a.get::<Vec<_>>("songs")?,
        )),
        // `names` or `lengths` has the one at each place in `order`.
        "queue.restOfAlbum" => json_buffer(&edits::rest_of_album(
            &a.get::<Vec<_>>("songs")?,
            current(a)?,
        )),
        "queue.window" => json_buffer(&edits::window(a.get("songs")?, a.get("picked")?)),
        "queue.sortByName" => json_buffer(&edits::sort_by_name(
            &order(a)?,
            current(a)?,
            &a.get::<Vec<_>>("names")?,
        )),
        "queue.sortByLength" => json_buffer(&edits::sort_by_length(
            &order(a)?,
            current(a)?,
            &a.get::<Vec<_>>("lengths")?,
        )),
        "queue.reverseUpNext" => json_buffer(&edits::reverse_up_next(&order(a)?, current(a)?)),
        "queue.mixUpNext" => {
            json_buffer(&edits::mix_up_next(&order(a)?, current(a)?, a.get("seed")?))
        }
        // The equaliser, as `{profile, filter, revision}`. `path` is the file it shares with the
        // equaliser app.
        "equaliser.read" => json_buffer(&equaliser::read(Path::new(a.text("path")?))?),
        "equaliser.choose" => {
            let path = Path::new(a.text("path")?);
            // It applies here even when the app cannot be told.
            json_buffer(&equaliser::choose(path, a.text("profile")?).0)
        }
        // Looking around a 360° video.
        "sphere.layoutOf" => json_buffer(&spherical::layout_of(Path::new(a.text("path")?))),
        "sphere.front" => json_buffer(&sphere::View::front(a.get("layout")?)),
        "sphere.turn" => json_buffer(
            &a.get::<sphere::View>("view")?
                .turned(a.get("right")?, a.get("up")?),
        ),
        "sphere.glide" => json_buffer(
            &a.get::<sphere::View>("view")?
                .glided(a.get("target")?, a.get("seconds")?),
        ),
        "sphere.drag" => json_buffer(&a.get::<sphere::View>("view")?.dragged(
            a.get("across")?,
            a.get("down")?,
            a.get("width")?,
        )),
        "sphere.widen" => json_buffer(&a.get::<sphere::View>("view")?.widened(a.get("degrees")?)),

        // What opening something does, and why a song cannot start.
        "playback.open" => json_buffer(&opening::plan(
            a.get("paths")?,
            a.get("isStreamingOn")?,
            a.get("wantsFolder")?,
        )),
        "playback.isRowOf" => json_buffer(&playing::is_row_of(&a.get("row")?, &a.get("song")?)),
        "playback.engine" => json_buffer(&Engine::of(a.text("path")?)),
        "playback.obstacle" => json_buffer(&opening::obstacle(
            a.text("path")?,
            a.get("isStreamingOn")?,
            a.get("hasYtDlp")?,
        )),
        "playback.item" => json_buffer(&opening::item_of(a.text("path")?)?),
        "playback.options" => json_buffer(&options::options(&a.get("choices")?)),
        "playback.lineLimit" => json_buffer(&quality::line_limit(
            a.text("quality")?,
            a.get("screenWidth")?,
            a.get("screenHeight")?,
        )),
        "playback.chapterJump" => json_buffer(&chapters::jump(
            &a.get::<Vec<_>>("starts")?,
            a.get("position")?,
            a.get("isForward")?,
        )),
        "playback.chapterMarks" => json_buffer(&chapters::marks(
            &a.get::<Vec<_>>("starts")?,
            a.get("duration")?,
        )),
        "playback.followChapters" => json_buffer(&chapters::follow(
            &a.get::<Vec<_>>("chapters")?,
            a.get("position")?,
            a.get("speed")?,
            a.get("before")?,
        )),
        "playback.previous" => json_buffer(&transport::previous(
            a.get("hasOneBefore")?,
            a.get("canSeek")?,
            a.get("restartsFirst")?,
            a.get("position")?,
        )),
        "playback.speeds" => json_buffer(&transport::SPEEDS),
        "playback.nextSpeed" => {
            json_buffer(&transport::next_speed(a.get("speed")?, a.get("faster")?))
        }
        "playback.seekTarget" => {
            json_buffer(&transport::seek_target(a.get("to")?, a.get("duration")?))
        }

        // The computer's own folders for music and videos: those it has.
        "system.mediaFolders" => json_buffer(&rise_system::folders::media()),
        // Moves files to the recycle bin, and gives those that could not go there.
        "system.moveToBin" => json_buffer(&rise_system::bin::take(&a.get::<Vec<_>>("paths")?)),
        "system.delete" => {
            rise_system::bin::delete(&a.get::<Vec<_>>("paths")?)?;
            json_buffer(&())
        }
        // Settings and the rest.
        // What to do again after the settings under `keys` went back to their defaults.
        "settings.renewed" => json_buffer(&changed::renewed(
            &a.get::<Vec<_>>("keys")?,
            a.get("hasSound")?,
        )),
        // What goes back to its defaults together: of a `group`, a `page`, or everything. Null for a
        // page without settings of its own.
        "settings.area" => json_buffer(&match (a.get("group")?, a.get("page")?) {
            (Some(group), _) => Some(Area::of_group(group)),
            (_, Some(page)) => Area::of_page(page),
            _ => Some(Area::everything()),
        }),
        "settings.search" => json_buffer(&search::find(
            a.text("query")?,
            &a.get::<Vec<_>>("entries")?,
            a.get("limit")?,
        )),
        // The page to go to from home at the start, null to stay; and whether one can be it.
        "settings.startPage" => {
            json_buffer(&start_page::start_page(a.text("chosen")?, a.text("last")?))
        }
        "settings.isPage" => json_buffer(&start_page::is_page(a.text("tag")?)),
        // The languages to prefer, by the country the computer is set up for.
        "settings.usualLanguages" => json_buffer(&spec::default_languages(&region::region())),
        // What a setting can be: `default`, `min`, `max`, `step` and `choices`.
        "settings.rule" => json_buffer(&spec::rule_for(a.text("key")?)),
        "settings.fit" => json_buffer(&spec::fitted(a.text("key")?, &a.get("value")?)),
        // How much to give up to save memory, for what the settings say.
        "settings.performance" => {
            let memory = rise_desktop::memory::installed();
            json_buffer(&performance::plan(a.text("choice")?, memory))
        }
        // The sidebar, which is kept as text.
        "settings.readSidebar" => json_buffer(&sidebar::read(a.text("text")?)),
        "settings.formatSidebar" => json_buffer(&sidebar::format(&a.get::<Vec<_>>("layout")?)),
        "settings.editSidebar" => json_buffer(&sidebar::edit(
            a.get("stored")?,
            a.text("id")?,
            a.get("edit")?,
        )),
        "settings.placeInSidebar" => json_buffer(&sidebar::place(
            a.get("stored")?,
            a.text("id")?,
            a.text("group")?,
            a.get::<Option<String>>("before")?.as_deref(),
        )),
        "settings.addSidebarGroup" => {
            json_buffer(&sidebar::add_group(a.get("stored")?, a.text("name")?))
        }
        "settings.renameSidebarGroup" => json_buffer(&sidebar::rename_group(
            a.get("stored")?,
            a.text("id")?,
            a.text("name")?,
        )),
        "settings.removeSidebarGroup" => {
            json_buffer(&sidebar::remove_group(a.get("stored")?, a.text("id")?))
        }
        // The playback controls, as `{left, center, right, overflow, text}`. `text` is what is stored.
        "settings.parseTransportLayout" => transport(&TransportLayout::parse(a.text("text")?)),
        "settings.placeTransportControl" => {
            let mut layout = TransportLayout::parse(a.text("text")?);
            layout.place(
                a.text("control")?,
                a.get("section")?,
                a.get("place")?,
                &a.get::<Vec<_>>("hidden")?,
            );
            transport(&layout)
        }
        // The audio CD in a drive, as `{discId, text, tracks}`.
        "cd.read" => json_buffer(&rise_system::cd::read(a.text("device")?)?),
        // The address that plays the video disc in a folder. `null` when there is none.
        "cd.inFolder" => json_buffer(&rise_system::cd::video_address(Path::new(a.text("path")?))),
        // Opens a drive to take its disc out.
        "cd.eject" => json_buffer(&rise_system::cd::eject(a.text("device")?)?),
        // The discs that can be played. This can wait for a drive.
        "cd.inserted" => json_buffer(&rise_system::cd::inserted()),
        // Where libmpv is, for what is not given it: looping videos, except on Windows.
        "mpv.useLibrary" => {
            rise_mpv::use_library(Path::new(a.text("path")?));
            json_buffer(&())
        }
        // The streams, chapters and container of a file.
        "media.inspect" => {
            let library = Path::new(a.text("library")?);
            let found = rise_mpv::inspect::inspect(library, a.text("path")?);
            json_buffer(&found.map_err(|e| CoreError::Unsupported(e.to_string()))?)
        }
        "midi.useSoundFont" => {
            rise_mpv::use_sound_font(Path::new(a.text("path")?));
            json_buffer(&())
        }
        "cd.nameDisc" => {
            let release: Option<cd_metadata::LookupRelease> = a.get("release")?;
            json_buffer(&cd_metadata::name_disc(
                &a.get::<Vec<_>>("numbers")?,
                &a.get("text")?,
                release.as_ref(),
                a.get("unknown")?,
            ))
        }
        "cd.key" => json_buffer(&cd_metadata::key_of_disc(
            a.text("discId")?,
            a.text("device")?,
            a.text("album")?,
        )),
        "cd.format" => json_buffer(&cd_rip::format_of(a.text("name")?)),

        // Lyrics. Text to parse is the body. A `path` may be a stream's, which has none of its own.
        "lyrics.parse" => json_buffer(&lyrics::parse_lrc(&text_of(body))),
        "lyrics.read" => json_buffer(&Sheet::of(&lyrics::file::read(a.text("path")?))),
        "lyrics.embed" => json_buffer(&lyrics::file::embed(a.text("path")?, a.text("lrc")?)?),

        "lyrics.sungLines" => json_buffer(&lyrics::sung_lines(&text_of(body))),

        // Lyrics that come with a `song`, and whether to look further with these `settings`.
        "lyrics.own" => {
            let sheet = Sheet::of(&lyrics::file::read(a.text("path")?));
            let settings: LyricsSettings = a.get("settings")?;
            json_buffer(&json!({
                "looksFurther": settings.wants_more_than(&sheet, a.text("title")?),
                "sheet": sheet,
            }))
        }
        // The words that come with a song, in one line; null when it has none.
        "lyrics.words" => {
            let sheet = Sheet::of(&lyrics::file::read(a.text("path")?));
            let words: Vec<&str> = sheet.text.split_whitespace().collect();
            json_buffer(&(!words.is_empty()).then(|| words.join(" ")))
        }
        // The settings kept in `folder`. A change also says whether to look for the lyrics again.
        "lyrics.settings" => json_buffer(&shown_settings(&LyricsSettings::read(folder_of(a)?))),
        "lyrics.changeSettings" => {
            let mut settings = LyricsSettings::read(folder_of(a)?);
            // Null puts them all back to what is usual.
            let looks_again = match a.get::<Option<_>>("changes")? {
                Some(changes) => settings.change(changes),
                None => {
                    settings = LyricsSettings::default();
                    true
                }
            };
            settings.save(folder_of(a)?)?;
            json_buffer(&json!({
                "settings": shown_settings(&settings),
                "looksAgain": looks_again,
            }))
        }
        "fonts.families" => json_buffer(&fonts::families()),
        "fonts.weights" => {
            let weights = fonts::weights(a.text("family")?).into_iter();
            let named =
                weights.map(|weight| json!({"name": weight_name(weight), "weight": weight}));
            json_buffer(&named.collect::<Vec<_>>())
        }

        // For an extension: another `method` with its `args`, if that is one it may use.
        "extensions.call" => dispatch(open_method(a)?, &open_args(a)?, body),

        // Installed extensions. Each takes the `host`, and answers with a `value` and a `log`.
        _ if method.starts_with("extensions.") => crate::extensions::call(method, a),

        // Tags. Null, or false, for a file whose tags are not known here, which is then as it was.
        "tags.read" => json_buffer(&known(details::read(Path::new(a.text("path")?)))?),
        "tags.write" => {
            let written = details::write(Path::new(a.text("path")?), &a.get("edit")?);
            json_buffer(&known(written)?.is_some())
        }
        // What the window of a file shows: its tags, and for what they lack what is known of the `item`.
        "tags.shown" => json_buffer(&a.get::<details::window::Playing>("item")?.shown()),
        "tags.save" => json_buffer(&a.get::<details::window::Save>("change")?.run()?),
        // What an edit changes: the fields of `now` that are not as `before`.
        "tags.changes" => json_buffer(
            &a.get::<details::Edit>("now")?
                .since(&a.get::<details::Edit>("before")?),
        ),
        // The separate values in a field's `text`, which is as `saved` until the user types in it.
        "tags.values" => json_buffer(&details::values::values_in(
            a.text("text")?,
            a.text("saved")?,
        )),
        "tags.textOf" => json_buffer(&details::values::text_of(&a.get::<Vec<_>>("values")?)),
        // What to do with the values songs `had`, from the `rows` they were listed in.
        "tags.valueChange" => json_buffer(&details::values::change_of(
            &a.get::<Vec<_>>("had")?,
            &a.get::<Vec<_>>("rows")?,
        )),
        // The songs of an album, and what they have alike.
        "tags.readAlbum" => json_buffer(&details::album::read(&a.get::<Vec<_>>("paths")?)),
        // Where the `songs` are once the `lines` of their list are in another order.
        "tags.number" => json_buffer(&details::numbering::number(
            &a.get::<Vec<_>>("songs")?,
            &a.get::<Vec<_>>("lines")?,
        )),
        // What `tags.writeAlbum` is to do.
        "tags.albumUpdate" => json_buffer(&details::album::update(
            a.get("edit")?,
            a.get("values")?,
            a.get("songs")?,
        )),
        // Answers with those it could not write.
        "tags.writeAlbum" => json_buffer(&details::album::write_all(
            &a.get::<Vec<_>>("paths")?,
            &a.get("edit")?,
            &a.get::<Vec<_>>("songs")?,
            &a.get::<Option<_>>("values")?.unwrap_or_default(),
        )),
        // The subtitles inside a video, and files of them to put in.
        "tracks.subtitles" => json_buffer(&details::subtitles::list(Path::new(a.text("path")?))?),
        "tracks.languages" => json_buffer(&details::subtitles::languages()),
        "tracks.checkSubtitles" => json_buffer(&known(details::subtitles::check(Path::new(
            a.text("path")?,
        )))?),
        "tracks.editSubtitles" => json_buffer(&details::subtitles::edit(
            Path::new(a.text("path")?),
            &a.get::<Vec<_>>("remove")?,
            &a.get::<Vec<_>>("add")?,
        )?),
        "tags.copy" => {
            let source = Path::new(a.text("source")?);
            let copied = details::copy(source, Path::new(a.text("destination")?));
            json_buffer(&known(copied)?.is_some())
        }

        // Converting a file: the formats, where it goes, and how long it still takes.
        "convert.choices" => json_buffer(&convert::choices(a.get("isVideo")?)),
        "convert.destination" => json_buffer(&convert::destination(
            a.text("source")?,
            a.text("extension")?,
            a.get("withSuffix")?,
        )),
        "convert.qualityName" => json_buffer(&convert::quality_name(a.get("percent")?)),
        // Null while it cannot be told.
        "convert.secondsLeft" => json_buffer(&convert::seconds_left(
            a.get("elapsedMs")?,
            a.get("percent")?,
        )),

        // Colours for the visualiser.
        // What can be changed about one, and what it is set to: `{tweaks, values, changed}`. `kept`
        // is what the settings have.
        "visualiser.tweaks" => {
            let (changed, id) = (Changed::read(a.text("kept")?), a.text("id")?);
            json_buffer(&json!({
                "tweaks": tweaks::of(id),
                "values": changed.values(id),
                "changed": changed.of(id),
            }))
        }
        "visualiser.style" => json_buffer(&Changed::read(a.text("kept")?).style()),
        "visualiser.styles" => json_buffer(&tweaks::STYLES),
        // These give what the settings are to have. Without a `value` a thing is as usual, and
        // without a `key` everything is.
        "visualiser.setTweak" => {
            let (mut changed, id) = (Changed::read(a.text("kept")?), a.text("id")?);
            match a.get::<Option<String>>("key")? {
                Some(key) => changed.set(id, &key, a.get("value")?),
                None => changed.reset(id),
            }
            json_buffer(&changed.text())
        }
        // The body is the list.
        "visualiser.catalogue" => json_buffer(&catalogue::read(&text_of(body))),
        "visualiser.nameOf" => json_buffer(&catalogue::Name::of(a.text("file")?)),
        "visualiser.categories" => json_buffer(&catalogue::CATEGORIES),
        "visualiser.find" => json_buffer(&catalogue::find(
            &catalogue::read(&text_of(body)),
            a.text("category")?,
            a.text("text")?,
            &a.get::<Vec<_>>("here")?,
        )),
        // Colours to draw in. None of them means that an effect keeps its own.
        "visualiser.accentPalette" => {
            let accent = accent::chosen().map(|(Colour(accent), _)| accent);
            json_buffer(&accent.map_or_else(Vec::new, visualiser::palette::of_accent))
        }
        "visualiser.textPalette" => {
            let colours: Vec<String> = a.get("colours")?;
            json_buffer(&visualiser::palette::of_text(&colours))
        }
        // For the visualiser extension up to 0.4.0, which shrinks the cover itself.
        "visualiser.picturePalette" => {
            let pixels: Vec<u8> = a.get("pixels")?;
            let picture = BgraImage::new(&pixels, a.get("width")?, a.get("height")?);
            json_buffer(&picture.map(|p| visualiser::palette::of_picture(&p)))
        }
        // The `cover` is the file, as base64.
        "visualiser.coverPalette" => {
            let cover = text::decode_base64(a.text("cover")?).unwrap_or_default();
            json_buffer(&visualiser::palette::of_cover(&cover))
        }

        // The listener's presets. `data` is where the extension keeps its own, `program` where its code
        // is.
        "visualiser.presets" => {
            let presets = presets(a)?;
            let all = presets.all().map_err(presets_lost)?;
            let chosen = presets.chosen(&all);
            json_buffer(&json!({"presets": all, "chosen": chosen}))
        }
        "visualiser.choosePreset" => {
            let chosen = presets(a)?.choose(a.text("id")?);
            json_buffer(&chosen.map_err(presets_lost)?)
        }
        // Null for a file that is no preset.
        "visualiser.importPreset" => {
            let imported = presets(a)?.import(Path::new(a.text("path")?));
            json_buffer(&imported.map_err(presets_lost)?)
        }

        // How it is to look, for each visualiser that is made.
        "visualiser.look.change" => {
            lock(&LOOK).change(a.get("changes")?);
            json_buffer(&Value::Null)
        }
        "visualiser.look.all" => json_buffer(lock(&LOOK).all()),
        "visualiser.look.preset" => json_buffer(&lock(&LOOK).preset()),

        // The files of presets and their pictures. The question `visualiser.picture` draws one.
        "visualiser.shelf.tidy" => {
            a.get::<Shelf>("shelf")?.tidy();
            json_buffer(&Value::Null)
        }
        "visualiser.shelf.picture" => {
            json_buffer(&a.get::<Shelf>("shelf")?.kept_picture(&a.get("of")?))
        }
        "visualiser.shelf.newestFirst" => {
            json_buffer(&a.get::<Shelf>("shelf")?.newest_first(a.get("ids")?))
        }
        // Moves it to the bin. It may have gone already.
        "visualiser.shelf.remove" => {
            if let Some(file) = a.get::<Shelf>("shelf")?.own(a.text("id")?) {
                let file = file.to_string_lossy().into_owned();
                if !rise_system::bin::take(&[file.clone()]).is_empty() {
                    let why = format!("`{file}` could not be moved to the bin");
                    return Err(CoreError::Refused(why).into());
                }
            }
            json_buffer(&Value::Null)
        }

        // A small PNG of a cover, for an extension to find colours in. The cover is the body.
        "visualiser.coverSample" => {
            json_buffer(&pictures::sample(body, 16).map(|small| text::encode_base64(&small)))
        }

        // Portable devices. A `path` is where an iPod's drive is.
        // Those that are plugged in. `after` waits for others than those of a `version`.
        "devices.watch.start" => json_buffer(&watched::start(a.get("places")?)?),
        "devices.watch.after" => json_buffer(&watched::after(a.get("number")?, a.get("version")?)),
        "devices.watch.eject" => json_buffer(&watched::eject(a.get("number")?, a.text("id")?)),
        "devices.watch.rename" => json_buffer(&watched::rename(
            a.get("number")?,
            a.text("id")?,
            a.text("name")?,
        )),
        // What the page of an Apple device shows, which can take a while. Null when it is gone.
        "devices.watch.details" => {
            let (number, id) = (a.get("number")?, a.text("id")?);
            let details = watched::details(number, id, Path::new(a.text("wallpapers")?));
            json_buffer(&details.as_deref())
        }
        "devices.watch.stop" => json_buffer(&watched::stop(a.get("number")?)),
        // The files of one that is no drive.
        "devices.files.media" => json_buffer(&portable::media(&a.get("place")?)),
        "devices.files.picture" => json_buffer(&portable::picture(&a.get("place")?, a.text("id")?)),
        "devices.files.copy" => json_buffer(&portable::copy(
            &a.get("place")?,
            a.text("id")?,
            a.text("name")?,
            Path::new(a.text("folder")?),
        )?),
        // Has another app open one, or a file with a `path`. An app cannot reach into the device, so
        // it gets a copy, in a folder of its own as names are used again.
        "devices.files.open" => {
            let path = if let Some(path) = a.get::<Option<PathBuf>>("path")? {
                path
            } else {
                let name = format!("rise-device-{}", unique());
                let folder = std::env::temp_dir().join(name);
                portable::copy(&a.get("place")?, a.text("id")?, a.text("name")?, &folder)?
            };
            shell::open(&path).map_err(|error| CoreError::io(&path, error))?;
            json_buffer(&Value::Null)
        }
        // Shows a device in the file manager, by its drive or else its `id`.
        "devices.show" => {
            let done = match a.get::<Option<String>>("path")? {
                Some(path) => shell::open_folder(Path::new(&path)),
                None => shell::open_device(a.text("id")?),
            };
            done.map_err(|error| CoreError::Refused(error.to_string()))?;
            json_buffer(&Value::Null)
        }
        // The first five are for extensions packaged before `devices.watch` was there.
        // What the devices extension lists, for the sidebar.
        "devices.sidebar" => json_buffer(&devices::sidebar::rows(&a.get("list")?)),
        "devices.classify" => json_buffer(&devices::classify(&a.get("device")?)),
        "devices.identify" => json_buffer(&devices::apple::identify(&a.get("clues")?)),
        "devices.ask" => json_buffer(&devices::usbmux::ask(a.text("udid")?)),
        "devices.telemetry" => json_buffer(&devices::telemetry::read(&a.get("answers")?)),
        "devices.name" => json_buffer(&connected::name(Path::new(a.text("path")?))),
        "devices.library" => json_buffer(&connected::library(Path::new(a.text("path")?))),
        "devices.rename" => json_buffer(&connected::rename(
            Path::new(a.text("path")?),
            a.text("name")?,
        )?),
        "devices.eject" => {
            let path: Option<String> = a.get("path")?;
            json_buffer(&connected::eject(
                a.text("id")?,
                path.as_deref().map(Path::new),
            ))
        }
        // iPhones and iPads. `libraries` is the folder with libimobiledevice in it.
        "devices.apple.read" => json_buffer(&apple::read(
            Path::new(a.text("libraries")?),
            a.text("udid")?,
            Path::new(a.text("wallpapers")?),
        )),
        "devices.apple.rename" => json_buffer(&apple::rename(
            Path::new(a.text("libraries")?),
            a.text("udid")?,
            a.text("name")?,
        )),
        "devices.apple.icons" => json_buffer(&apple::icons(
            Path::new(a.text("libraries")?),
            a.text("udid")?,
            &a.get::<Vec<_>>("apps")?,
            Path::new(a.text("folder")?),
        )?),
        // The documents of an app on one. The number `open` gives is good until `close`.
        "devices.documents.open" => json_buffer(&documents::open(
            Path::new(a.text("libraries")?),
            a.text("udid")?,
            a.text("app")?,
        )),
        "devices.documents.close" => json_buffer(&documents::close(a.get("number")?)),
        "devices.documents.list" => {
            json_buffer(&documents::list(a.get("number")?, a.text("folder")?)?)
        }
        "devices.documents.save" => json_buffer(&documents::save(
            a.get("number")?,
            &a.get::<Vec<_>>("paths")?,
            Path::new(a.text("folder")?),
        )?),
        "devices.documents.add" => json_buffer(&documents::add_files(
            a.get("number")?,
            &a.get::<Vec<_>>("files")?,
            a.text("folder")?,
        )?),
        "devices.documents.delete" => json_buffer(&documents::delete(
            a.get("number")?,
            &a.get::<Vec<_>>("paths")?,
        )?),
        // New software for a device, which is known by a number until `progress` tells its end.
        "devices.firmware.start" => json_buffer(&firmware::start(a.get("order")?)?),
        // Waits for something else than what is `known`, when that is given.
        "devices.firmware.progress" => {
            json_buffer(&firmware::progress(a.get("number")?, a.get("known")?)?)
        }
        "devices.firmware.stop" => json_buffer(&firmware::stop(a.get("number")?)),
        "devices.wallpaper" => json_buffer(&devices::wallpapers::pick(
            &a.get::<Vec<_>>("names")?,
            a.text("version")?,
            a.get("isPad")?,
        )),

        // Where the app keeps its files, and the pictures among them, by `kind`.
        "folders.app" => json_buffer(&json!({
            "local": folders::local(),
            "data": folders::data(),
            "state": folders::state(),
            "cache": folders::cache(),
            "shared": folders::shared(),
            "passing": folders::passing(),
        })),
        "pictures.folders" => json_buffer(&picture_cache()),
        "pictures.clear" => json_buffer(&picture_cache().clear(a.get("kind")?)),
        "pictures.forgetPassing" => json_buffer(&picture_cache().forget_passing()),
        "pictures.trim" => json_buffer(&picture_cache().trim()),
        // The file of an artist's logo that stands out on a light or dark page.
        "pictures.logoFor" => json_buffer(&pictures::logo_for(
            Path::new(a.text("logo")?),
            a.get("onLight")?,
        )),
        // What the system started the app for.
        "launch.plan" => json_buffer(&launch::plan(&a.get("launch")?)),
        "launch.isForMenu" => json_buffer(&launch::is_for_menu(&a.get::<Vec<_>>("commandLine")?)),
        // What can be done with an item beyond playing it.
        "playback.actions" => json_buffer(&actions::all()),
        "playback.canRunAction" => json_buffer(&actions::can_run(
            a.get("requires")?,
            a.get("features")?,
            a.get("isVisualising")?,
        )),
        "playback.aspectCommand" => json_buffer(&actions::aspect_command(a.text("shape")?)),
        "playback.drawingSize" => {
            json_buffer(&actions::drawing_size(a.get("width")?, a.get("height")?))
        }

        // Files. A picture to keep is the body.
        "files.nameFor" => json_buffer(&files::name_for_bytes(body)),
        "files.keepPicture" => json_buffer(&files::keep_picture(
            Path::new(a.text("folder")?),
            a.text("key")?,
            body,
        )?),
        "files.plugins" => json_buffer(&plugins::plugins_in(Path::new(a.text("folder")?))),
        "files.importPlugins" => json_buffer(&plugins::import(
            &a.get::<Vec<_>>("files")?,
            Path::new(a.text("folder")?),
        )?),

        _ if method.starts_with("desktop.") => desktop::call(method, args, body),
        _ => Err(FfiError::invalid(format!("there is no method `{method}`"))),
    }
}

fn transport(layout: &TransportLayout) -> FfiResult<RiseBuffer> {
    #[derive(serde::Serialize)]
    struct Stored<'a> {
        #[serde(flatten)]
        layout: &'a TransportLayout,
        text: String,
    }
    json_buffer(&Stored {
        layout,
        text: layout.text(),
    })
}

fn order(args: &Args) -> FfiResult<Vec<i32>> {
    args.get("order")
}

fn current(args: &Args) -> FfiResult<i32> {
    args.get("current")
}

fn picked(args: &Args) -> FfiResult<Vec<i32>> {
    args.get("picked")
}

/// Takes a file that is not supported as an answer rather than a failure.
fn known<T>(result: CoreResult<T>) -> FfiResult<Option<T>> {
    match result {
        Ok(value) => Ok(Some(value)),
        Err(CoreError::Unsupported(_)) => Ok(None),
        Err(error) => Err(error.into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::abi::rise_buffer_free;
    use std::ffi::CString;

    fn call(method: &str, args: &str, body: &[u8]) -> Result<String, RiseStatus> {
        let method = CString::new(method).expect("no NUL");
        let args = CString::new(args).expect("no NUL");
        let mut out = RiseBuffer::empty();
        // SAFETY: valid strings, body and out pointer.
        let status = unsafe {
            rise_call(
                method.as_ptr(),
                args.as_ptr(),
                body.as_ptr(),
                body.len(),
                &mut out,
            )
        };
        if status != RiseStatus::Ok {
            return Err(status);
        }
        // SAFETY: a buffer of `len` bytes from this library, copied and then freed once.
        let text = unsafe {
            String::from_utf8_lossy(std::slice::from_raw_parts(out.data, out.len)).into_owned()
        };
        // SAFETY: freed exactly once.
        unsafe { rise_buffer_free(out) };
        Ok(text)
    }

    #[test]
    fn methods_answer_in_json() {
        assert_eq!(
            call("albums.baseTitle", r#"{"title":"Lover (Deluxe)"}"#, b"").as_deref(),
            Ok("\"lover\"")
        );
        assert_eq!(
            call(
                "queue.playNext",
                r#"{"order":[0,1,2],"current":0,"picked":[2]}"#,
                b""
            )
            .as_deref(),
            Ok("[0,2,1]")
        );
        assert_eq!(
            call("lyrics.parse", "{}", b"[00:01.00]One").map(|text| text.contains("One")),
            Ok(true)
        );
    }

    #[test]
    fn mistakes_are_invalid_arguments() {
        assert_eq!(call("nope", "{}", b""), Err(RiseStatus::InvalidArgument));
        assert_eq!(
            call("albums.baseTitle", "{}", b""),
            Err(RiseStatus::InvalidArgument)
        );
        assert_eq!(
            call("albums.baseTitle", "[]", b""),
            Err(RiseStatus::InvalidArgument)
        );
    }
}
