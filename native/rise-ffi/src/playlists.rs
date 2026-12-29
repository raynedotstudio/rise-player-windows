//! The listener's playlists, kept as M3U, M3U8, PLS or XSPF files.

use std::ffi::c_char;

use rise_core::playlists::saved::SavedPlaylist;
use rise_core::playlists::service::{self, NewPlaylist, Playlists};
use serde_json::Value;

use crate::abi::{
    guard, handle_arg, json_arg, json_buffer, str_arg, write_out, FfiError, FfiResult, RiseBuffer,
    RiseStatus,
};
use crate::call::Args;
use crate::library::RiseLibrary;
use crate::settings::RiseSettings;

/// The listener's playlists, whose list is in `settings`: calls the function named `method` with the
/// members of the JSON object `args`, and writes its result as JSON. `folder` is where the ones made
/// in the app are kept. A `playlist` is a `SavedPlaylist` (`name`, `filePath`, `coverPath`,
/// `description`), known by its file. `library` is for the running times in `summaries`, and may be
/// null.
///
/// # Safety
/// `settings` must be a live handle, `library` null or one; `folder`, `method` and `args` valid string
/// arguments and `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_playlists_call(
    settings: *const RiseSettings,
    library: *const RiseLibrary,
    folder: *const c_char,
    method: *const c_char,
    args: *const c_char,
    out: *mut RiseBuffer,
) -> RiseStatus {
    guard(|| {
        // SAFETY: caller contract.
        let (settings, library, folder, method, args) = unsafe {
            (
                handle_arg(settings, "settings")?,
                library.as_ref(),
                str_arg(folder, "folder")?,
                str_arg(method, "method")?,
                Args(json_arg(args, "args")?),
            )
        };
        let playlists = Playlists::new(&settings.0, folder);
        let answer = call(&playlists, library, method, &args)?;
        // SAFETY: caller contract.
        unsafe { write_out(out, answer, "out") }
    })
}

fn call(
    playlists: &Playlists<'_>,
    library: Option<&RiseLibrary>,
    method: &str,
    a: &Args,
) -> FfiResult<RiseBuffer> {
    let playlist = || a.get::<SavedPlaylist>("playlist");
    match method {
        "all" => return json_buffer(&playlists.all()),
        "summaries" => return json_buffer(&playlists.summaries(library.map(|l| &l.0))?),
        "entries" => return json_buffer(&service::entries(&playlist()?)?),
        "create" => {
            let new: NewPlaylist = a.get("new")?;
            return json_buffer(&playlists.create(new, a.get("songs")?)?);
        }
        // Null for a file without tracks.
        "import" => return json_buffer(&playlists.import(a.text("path")?)?),
        "setCover" => {
            let picture: Option<String> = a.get("picture")?;
            return json_buffer(&playlists.set_cover(&playlist()?, picture.as_deref())?);
        }
        "setDescription" => {
            let text: Option<String> = a.get("description")?;
            return json_buffer(&playlists.set_description(&playlist()?, text.as_deref())?);
        }
        // The favourites, which are made when they are not there, with `name` for a name.
        "favourites" => return json_buffer(&playlists.favourites(a.text("name")?)?),
        "favouritePaths" => return json_buffer(&playlists.favourite_paths()?),
        // What the streamed songs in the playlists are called.
        "songDetails" => return json_buffer(&playlists.song_details()),
        // Gives how many were not there yet.
        "addFavourites" => return json_buffer(&playlists.add_favourites(a.get("songs")?)?),
        "removeFavourites" => playlists.remove_favourites(&a.get::<Vec<_>>("paths")?)?,
        // Makes the favourites follow the services' `liked` songs. Gives whether anything changed.
        "followFavourites" => {
            return json_buffer(&playlists.follow_favourites(a.get("liked")?)?);
        }
        "rename" => playlists.rename(&playlist()?.file_path, a.text("name")?)?,
        "remove" => playlists.remove(&playlist()?.file_path)?,
        "append" => playlists.append(&playlist()?, a.get("songs")?)?,
        "moveEntry" => service::move_entry(&playlist()?, a.get("index")?, a.get("offset")?)?,
        "removeEntry" => service::remove_entry(&playlist()?, a.get("index")?)?,
        "export" => {
            let playlist = playlist()?;
            let entries = service::entries(&playlist)?;
            let description = playlist.description.as_deref();
            service::export(&entries, a.text("path")?, description)?;
        }
        // Any tracks, such as the queue's.
        "write" => {
            let entries: Vec<String> = a.get("entries")?;
            service::export(&entries, a.text("path")?, None)?;
        }
        _ => {
            return Err(FfiError::invalid(format!(
                "playlists have no method `{method}`"
            )))
        }
    }
    json_buffer(&Value::Null)
}
