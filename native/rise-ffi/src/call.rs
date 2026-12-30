//! One export for the core's stateless rules. Each is a pure function of a few small arguments
//! and, for the parsers, the response a service sent; a shell reaches it by name, so adding one
//! takes a line here and no new symbol. Objects with state, and anything called many times a
//! second, have exports of their own.
//!
//! Names are `area.function`. Arguments cross as one JSON object, whose members are named in
//! the table in [`dispatch`]; a parser's input crosses as bytes, so a large response is not
//! escaped and parsed twice.

use std::ffi::c_char;
use std::path::Path;

use rise_core::colour::{self, Colour};
use rise_core::imaging::BgraImage;
use rise_core::library::service::new_folders;
use rise_core::lyrics::{self, Sheet};
use rise_core::media::{details, formats, source, spherical};
use rise_core::playback::conductor::Engine;
use rise_core::playback::{
    chapters, edits, equaliser, opening, options, plugins, sphere, transport,
};
use rise_core::settings::{changed, search, sidebar, spec};
use rise_core::streaming::apple::{itunes, link};
use rise_core::streaming::client::{is_fresh, service_to_show, Tab};
use rise_core::streaming::{
    albums, cards, covers, deezer, discography, item_ref, quality, search_page,
};
use rise_core::transport::TransportLayout;
use rise_core::{
    cd_metadata, cd_rip, devices, files, pictures, text, visualiser, CoreError, CoreResult,
};
use rise_system::devices as connected;
use rise_system::devices::apple::{self, documents};
use rise_system::devices::files as portable;
use rise_system::{web, window_morph};
use serde::de::DeserializeOwned;
use serde_json::{Map, Value};

use crate::abi::{
    bytes_arg, guard, json_arg, json_buffer, str_arg, write_out, FfiError, FfiResult, RiseBuffer,
    RiseStatus,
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

/// A body that is text. Anything that is not UTF-8 in it is replaced.
fn text_of(body: &[u8]) -> std::borrow::Cow<'_, str> {
    String::from_utf8_lossy(body)
}

/// A picture `width` pixels wide.
fn picture<'a>(args: &Args, body: &'a [u8]) -> FfiResult<BgraImage<'a>> {
    let width: usize = args.get("width")?;
    let height = (body.len() / 4).checked_div(width).unwrap_or(0);
    BgraImage::new(body, width, height).ok_or_else(|| FfiError::invalid("there is no picture"))
}

/// Runs a method. The names in quotes after a method are its arguments.
#[allow(clippy::too_many_lines)] // A flat table: one line for each method.
fn dispatch(method: &str, args: &Args, body: &[u8]) -> FfiResult<RiseBuffer> {
    let a = args;
    match method {
        // Colours, as `0xRRGGBB`. A picture is the body: packed BGRA.
        "colour.pageBackground" => {
            json_buffer(&colour::page_background(&picture(a, body)?).map(Colour))
        }
        "colour.accent" => json_buffer(&colour::accent(&picture(a, body)?).map(Colour)),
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
        "media.displayName" => json_buffer(&source::display_name(a.text("path")?)),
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
        "streaming.exploreTabs" => json_buffer(&Tab::of(a.get("signedIn")?)),
        "streaming.serviceToShow" => json_buffer(&service_to_show(
            a.get("shown")?,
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
        "streaming.parseItemRef" => json_buffer(&item_ref::parse(a.text("pathOrUrl")?)),
        "deezer.searchPage" => json_buffer(&deezer::search_page(a.text("query")?)),
        "deezer.find" => json_buffer(&deezer::find(
            body,
            a.get("kind")?,
            a.text("title")?,
            a.text("artist")?,
        )),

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

        "search.sections" => json_buffer(&search_page::sections(
            a.get("filter")?,
            &a.get::<Vec<_>>("library")?,
            &a.get::<Vec<_>>("online")?,
        )),
        "library.newFolders" => {
            json_buffer(&new_folders(&a.get::<Vec<_>>("known")?, a.get("picked")?))
        }

        // The queue: each takes the playing `order` and the `current` position.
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
        "settings.search" => json_buffer(&search::find(
            a.text("query")?,
            &a.get::<Vec<_>>("entries")?,
            a.get("limit")?,
        )),
        "settings.languagesFor" => json_buffer(&spec::default_languages(a.text("region")?)),
        // What a setting can be: `default`, `min`, `max`, `step` and `choices`.
        "settings.rule" => json_buffer(&spec::rule_for(a.text("key")?)),
        "settings.fit" => json_buffer(&spec::fitted(a.text("key")?, &a.get("value")?)),
        // The sidebar, which is kept as text.
        "settings.readSidebar" => json_buffer(&sidebar::read(a.text("text")?)),
        "settings.formatSidebar" => json_buffer(&sidebar::format(&a.get::<Vec<_>>("layout")?)),
        "settings.editSidebar" => json_buffer(&sidebar::edit(
            a.get("stored")?,
            a.text("section")?,
            a.text("item")?,
            a.get("edit")?,
        )),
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
        // The discs that can be played, and what the app was started with. Both can wait for a drive.
        "cd.inserted" => json_buffer(&rise_system::cd::inserted()),
        "cd.openedWith" => json_buffer(&rise_system::cd::opened_with(a.text("argument")?)),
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
        "cd.format" => json_buffer(&cd_rip::format_of(a.text("name")?)),
        "cd.ripPlan" => json_buffer(&cd_rip::plan(
            &a.get::<Vec<_>>("tracks")?,
            a.text("format")?,
            a.get("kbps")?,
        )),

        // Lyrics. Text to parse is the body. A `path` may be a stream's, which has none of its own.
        "lyrics.parse" => json_buffer(&lyrics::parse_lrc(&text_of(body))),
        "lyrics.read" => json_buffer(&Sheet::of(&lyrics::file::read(a.text("path")?))),
        "lyrics.embed" => json_buffer(&lyrics::file::embed(a.text("path")?, a.text("lrc")?)?),

        // Installed extensions. Each takes the `host`, and answers with a `value` and a `log`.
        _ if method.starts_with("extensions.") => crate::extensions::call(method, a),

        // Tags. Null, or false, for a file whose tags are not known here, which is then as it was.
        "tags.read" => json_buffer(&known(details::read(Path::new(a.text("path")?)))?),
        "tags.write" => {
            let written = details::write(Path::new(a.text("path")?), &a.get("edit")?);
            json_buffer(&known(written)?.is_some())
        }
        // The songs of an album, and what they have alike.
        "tags.readAlbum" => json_buffer(&details::album::read(&a.get::<Vec<_>>("paths")?)),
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

        // Colours for the visualiser.
        "visualiser.accentPalette" => {
            let Colour(accent) = a.get("colour")?;
            json_buffer(&visualiser::palette::of_accent(accent))
        }
        "visualiser.textPalette" => {
            let colours: Vec<String> = a.get("colours")?;
            json_buffer(&visualiser::palette::of_text(&colours))
        }
        "visualiser.picturePalette" => {
            let pixels: Vec<u8> = a.get("pixels")?;
            let picture = BgraImage::new(&pixels, a.get("width")?, a.get("height")?);
            json_buffer(&picture.map(|p| visualiser::palette::of_picture(&p)))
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
        // The first five are for extensions packaged before `devices.watch` was there.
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
        "devices.firmware.progress" => json_buffer(&firmware::progress(a.get("number")?)?),
        "devices.firmware.stop" => json_buffer(&firmware::stop(a.get("number")?)),
        "devices.wallpaper" => json_buffer(&devices::wallpapers::pick(
            &a.get::<Vec<_>>("names")?,
            a.text("version")?,
            a.get("isPad")?,
        )),

        // Files. A picture to keep is the body.
        "files.mediaKey" => json_buffer(&files::media_key(a.text("path")?)?),
        "files.keepPicture" => json_buffer(&files::keep_picture(
            Path::new(a.text("folder")?),
            a.text("key")?,
            body,
        )?),
        "files.trimPictures" => json_buffer(&files::trim_pictures(
            Path::new(a.text("folder")?),
            a.get("most")?,
        )),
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
