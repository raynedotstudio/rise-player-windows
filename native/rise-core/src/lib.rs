pub mod cd;
pub mod devices;
pub mod layout;
pub mod library;
pub mod links;
pub mod lyrics;
pub mod matching;
pub mod mpv;
pub mod mpv_rules;
pub mod playlists;
pub mod queue;
pub mod search;
pub mod settings;
pub mod sidebar_layout;
pub mod spherical;
pub mod streaming;
pub mod tags;
pub mod transport_layout;
pub mod video;

use crate::library::{IndexedItem, LibraryDb};
use crate::queue::PlaybackQueue;
use crate::tags::{read_media_tags, write_media_tags, WriteTagsInput};
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::path::Path;
use std::ptr;

#[repr(C)]
pub struct RiseMediaTags {
    pub title: *mut c_char,
    pub artist: *mut c_char,
    pub album: *mut c_char,
    pub genre: *mut c_char,
    pub year: u32,
    pub track_number: u32,
    pub duration_ms: u64,
    pub rating: f64,
    pub has_rating: u8,
    pub is_video: u8,
    pub artwork_ptr: *mut u8,
    pub artwork_len: usize,
}

#[repr(C)]
pub struct RiseIndexedItem {
    pub path: *mut c_char,
    pub name: *mut c_char,
    pub extension: *mut c_char,
    pub size_bytes: i64,
    pub modified_ticks: i64,
    pub created_ticks: i64,
    pub title: *mut c_char,
    pub album: *mut c_char,
    pub artist: *mut c_char,
    pub genre: *mut c_char,
    pub year: u32,
    pub duration_ms: i64,
    pub rating: f64,
    pub has_rating: u8,
    pub track_number: u32,
}

fn to_c_str(opt: Option<&str>) -> *mut c_char {
    match opt {
        Some(s) => CString::new(s)
            .map(CString::into_raw)
            .unwrap_or(ptr::null_mut()),
        None => ptr::null_mut(),
    }
}

unsafe fn free_c_str(p: *mut c_char) {
    if !p.is_null() {
        drop(CString::from_raw(p));
    }
}

unsafe fn cstr_to_str<'a>(p: *const c_char) -> Option<&'a str> {
    if p.is_null() {
        return None;
    }
    CStr::from_ptr(p).to_str().ok()
}

#[no_mangle]
pub unsafe extern "C" fn rise_read_tags(
    path_utf8: *const c_char,
    include_artwork: u8,
    out_tags: *mut RiseMediaTags,
) -> i32 {
    let Some(path_str) = cstr_to_str(path_utf8) else {
        return 0;
    };
    if out_tags.is_null() {
        return 0;
    }

    let Some(tags) = read_media_tags(Path::new(path_str), include_artwork != 0) else {
        return 0;
    };

    let (artwork_ptr, artwork_len) = match tags.artwork {
        Some(mut bytes) if !bytes.is_empty() => {
            bytes.shrink_to_fit();
            let len = bytes.len();
            let ptr = bytes.as_mut_ptr();
            std::mem::forget(bytes);
            (ptr, len)
        }
        _ => (ptr::null_mut(), 0),
    };

    *out_tags = RiseMediaTags {
        title: to_c_str(tags.title.as_deref()),
        artist: to_c_str(tags.artist.as_deref()),
        album: to_c_str(tags.album.as_deref()),
        genre: to_c_str(tags.genre.as_deref()),
        year: tags.year,
        track_number: tags.track_number,
        duration_ms: tags.duration_ms,
        rating: tags.rating.unwrap_or(0.0),
        has_rating: u8::from(tags.rating.is_some()),
        is_video: u8::from(tags.is_video),
        artwork_ptr,
        artwork_len,
    };
    1
}

#[no_mangle]
pub unsafe extern "C" fn rise_free_tags(tags: *mut RiseMediaTags) {
    if tags.is_null() {
        return;
    }
    let t = &mut *tags;
    free_c_str(t.title);
    free_c_str(t.artist);
    free_c_str(t.album);
    free_c_str(t.genre);
    if !t.artwork_ptr.is_null() && t.artwork_len > 0 {
        drop(Vec::from_raw_parts(t.artwork_ptr, t.artwork_len, t.artwork_len));
    }
    *t = std::mem::zeroed();
}

#[no_mangle]
pub unsafe extern "C" fn rise_write_tags(
    path_utf8: *const c_char,
    title_utf8: *const c_char,
    artist_utf8: *const c_char,
    album_utf8: *const c_char,
    album_artist_utf8: *const c_char,
    genre_utf8: *const c_char,
    track_number: u32,
    track_count: u32,
    year: u32,
    artwork_ptr: *const u8,
    artwork_len: usize,
) -> i32 {
    let Some(path_str) = cstr_to_str(path_utf8) else {
        return 0;
    };
    let artwork = if !artwork_ptr.is_null() && artwork_len > 0 {
        Some(std::slice::from_raw_parts(artwork_ptr, artwork_len))
    } else {
        None
    };

    let input = WriteTagsInput {
        title: cstr_to_str(title_utf8),
        artist: cstr_to_str(artist_utf8),
        album: cstr_to_str(album_utf8),
        album_artist: cstr_to_str(album_artist_utf8),
        genre: cstr_to_str(genre_utf8),
        track_number,
        track_count,
        year,
        artwork,
    };

    i32::from(write_media_tags(Path::new(path_str), &input))
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_open(db_path_utf8: *const c_char) -> *mut LibraryDb {
    let Some(path_str) = cstr_to_str(db_path_utf8) else {
        return ptr::null_mut();
    };
    match LibraryDb::open(Path::new(path_str)) {
        Ok(db) => Box::into_raw(Box::new(db)),
        Err(_) => ptr::null_mut(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_close(handle: *mut LibraryDb) {
    if !handle.is_null() {
        drop(Box::from_raw(handle));
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_scan(
    handle: *mut LibraryDb,
    folders: *const *const c_char,
    folder_count: usize,
    extensions: *const *const c_char,
    extension_count: usize,
    out_changed: *mut u8,
) -> i32 {
    if handle.is_null() {
        return 0;
    }
    let db = &mut *handle;

    let mut folder_vec = Vec::with_capacity(folder_count);
    if !folders.is_null() {
        for i in 0..folder_count {
            if let Some(s) = cstr_to_str(*folders.add(i)) {
                folder_vec.push(s.to_owned());
            }
        }
    }

    let mut ext_vec = Vec::with_capacity(extension_count);
    if !extensions.is_null() {
        for i in 0..extension_count {
            if let Some(s) = cstr_to_str(*extensions.add(i)) {
                ext_vec.push(s.to_owned());
            }
        }
    }

    match db.scan(&folder_vec, &ext_vec) {
        Ok(changed) => {
            if !out_changed.is_null() {
                *out_changed = u8::from(changed);
            }
            1
        }
        Err(_) => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_get_last_indexed(
    handle: *mut LibraryDb,
    out_ticks: *mut i64,
) -> u8 {
    if handle.is_null() || out_ticks.is_null() {
        return 0;
    }
    let db = &*handle;
    match db.last_indexed_ticks() {
        Some(t) => {
            *out_ticks = t;
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_query_items(
    handle: *mut LibraryDb,
    offset: usize,
    limit: usize,
    search_utf8: *const c_char,
    out_items: *mut *mut RiseIndexedItem,
    out_count: *mut usize,
    out_total_count: *mut usize,
) -> i32 {
    if handle.is_null() || out_items.is_null() || out_count.is_null() {
        return 0;
    }
    let db = &*handle;
    let search = cstr_to_str(search_utf8);

    let Ok((items, total)) = db.query_items(offset, limit, search) else {
        return 0;
    };

    let mut ffi_items: Vec<RiseIndexedItem> = items.into_iter().map(to_ffi_item).collect();
    ffi_items.shrink_to_fit();
    let count = ffi_items.len();
    let ptr = ffi_items.as_mut_ptr();
    std::mem::forget(ffi_items);

    *out_items = ptr;
    *out_count = count;
    if !out_total_count.is_null() {
        *out_total_count = total;
    }
    1
}

fn to_ffi_item(item: IndexedItem) -> RiseIndexedItem {
    RiseIndexedItem {
        path: to_c_str(Some(&item.path)),
        name: to_c_str(Some(&item.name)),
        extension: to_c_str(Some(&item.extension)),
        size_bytes: item.size_bytes,
        modified_ticks: item.modified_ticks,
        created_ticks: item.created_ticks,
        title: to_c_str(item.title.as_deref()),
        album: to_c_str(item.album.as_deref()),
        artist: to_c_str(item.artist.as_deref()),
        genre: to_c_str(item.genre.as_deref()),
        year: item.year,
        duration_ms: item.duration_ms,
        rating: item.rating.unwrap_or(0.0),
        has_rating: u8::from(item.rating.is_some()),
        track_number: item.track_number,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_library_free_items(items: *mut RiseIndexedItem, count: usize) {
    if items.is_null() || count == 0 {
        return;
    }
    let vec = Vec::from_raw_parts(items, count, count);
    for item in vec {
        free_c_str(item.path);
        free_c_str(item.name);
        free_c_str(item.extension);
        free_c_str(item.title);
        free_c_str(item.album);
        free_c_str(item.artist);
        free_c_str(item.genre);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn temp_dir(name: &str) -> std::path::PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let dir = std::env::temp_dir().join(format!("rise_core_{name}_{nanos}"));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn write_test_mp3(path: &Path) {
        const FRAME_LEN: usize = 417;
        let mut frame = [0u8; FRAME_LEN];
        frame[0] = 0xFF;
        frame[1] = 0xFB;
        frame[2] = 0x90;
        frame[3] = 0x00;
        let mut buf = Vec::with_capacity(FRAME_LEN * 20);
        for _ in 0..20 {
            buf.extend_from_slice(&frame);
        }
        fs::write(path, buf).unwrap();
    }

    #[test]
    fn scan_indexes_and_skips_corrupt_files() {
        let root = temp_dir("scan");
        let media = root.join("media");
        fs::create_dir_all(&media).unwrap();
        write_test_mp3(&media.join("song.mp3"));
        fs::write(media.join("bad.m4a"), b"not-a-valid-mp4").unwrap();

        let db_path = root.join("library.db");
        let mut db = LibraryDb::open(&db_path).unwrap();
        let folders = vec![media.to_string_lossy().into_owned()];
        let exts = vec![".mp3".to_owned(), ".m4a".to_owned()];

        assert!(db.scan(&folders, &exts).unwrap());
        let (items, total) = db.query_items(0, 0, None).unwrap();
        assert_eq!(total, 1);
        assert_eq!(items.len(), 1);
        assert_eq!(items[0].name, "song.mp3");

        // Second scan with no changes returns false.
        assert!(!db.scan(&folders, &exts).unwrap());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn write_and_read_tags_round_trip() {
        let root = temp_dir("write_tags");
        let mp3 = root.join("track.mp3");
        write_test_mp3(&mp3);

        let input = WriteTagsInput {
            title: Some("Track One"),
            artist: Some("Rise Artist"),
            album: Some("Rise Album"),
            album_artist: Some("Rise Album Artist"),
            genre: Some("Electronic"),
            track_number: 1,
            track_count: 10,
            year: 2026,
            artwork: None,
        };
        assert!(write_media_tags(&mp3, &input));

        let read_back = read_media_tags(&mp3, false).unwrap();
        assert_eq!(read_back.title.as_deref(), Some("Track One"));
        assert_eq!(read_back.artist.as_deref(), Some("Rise Artist"));
        assert_eq!(read_back.album.as_deref(), Some("Rise Album"));
        assert_eq!(read_back.genre.as_deref(), Some("Electronic"));
        assert_eq!(read_back.track_number, 1);
        assert_eq!(read_back.year, 2026);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn open_replaces_legacy_json_cache_file() {
        let root = temp_dir("legacy_json");
        let db_path = root.join("library-index.json");
        fs::write(&db_path, br#"{"Items":[]}"#).unwrap();

        let db = LibraryDb::open(&db_path).unwrap();
        let (_, total) = db.query_items(0, 0, None).unwrap();
        assert_eq!(total, 0);
        let _ = fs::remove_dir_all(&root);
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_normalize_search_text(
    input_utf8: *const c_char,
    out_buf: *mut u8,
    out_cap: usize,
) -> i32 {
    let text = cstr_to_str(input_utf8).unwrap_or("");
    let normalized = search::normalize_for_search(text);
    let bytes = normalized.as_bytes();
    if bytes.len() > i32::MAX as usize {
        return -1;
    }
    if out_buf.is_null() || out_cap < bytes.len() {
        return -(bytes.len() as i32) - 1;
    }
    ptr::copy_nonoverlapping(bytes.as_ptr(), out_buf, bytes.len());
    bytes.len() as i32
}

#[no_mangle]
pub unsafe extern "C" fn rise_score_search_entry(
    title_utf8: *const c_char,
    artist_utf8: *const c_char,
    album_utf8: *const c_char,
    filename_utf8: *const c_char,
    normalized_lyrics_utf8: *const c_char,
    normalized_query_utf8: *const c_char,
) -> i32 {
    let title = cstr_to_str(title_utf8).unwrap_or("");
    let artist = cstr_to_str(artist_utf8).unwrap_or("");
    let album = cstr_to_str(album_utf8).unwrap_or("");
    let filename = cstr_to_str(filename_utf8).unwrap_or("");
    let lyrics = cstr_to_str(normalized_lyrics_utf8).unwrap_or("");
    let query = cstr_to_str(normalized_query_utf8).unwrap_or("");
    search::score_search_entry(title, artist, album, filename, lyrics, query)
}

#[no_mangle]
pub unsafe extern "C" fn rise_contains_normalized(
    text_utf8: *const c_char,
    normalized_query_utf8: *const c_char,
) -> i32 {
    let text = cstr_to_str(text_utf8).unwrap_or("");
    let query = cstr_to_str(normalized_query_utf8).unwrap_or("");
    if text.is_empty() || query.is_empty() {
        return 0;
    }
    i32::from(search::normalize_for_search(text).contains(query))
}

#[no_mangle]
pub unsafe extern "C" fn rise_score_youtube_candidate(
    track_title_utf8: *const c_char,
    track_duration_ms: i64,
    candidate_title_utf8: *const c_char,
    candidate_duration_ms: i64,
) -> i32 {
    let track_title = cstr_to_str(track_title_utf8).unwrap_or("");
    let candidate_title = cstr_to_str(candidate_title_utf8).unwrap_or("");
    matching::score_youtube_candidate(track_title, track_duration_ms, candidate_title, candidate_duration_ms)
}

#[no_mangle]
pub unsafe extern "C" fn rise_bgra_copy_opaque(
    src_ptr: *const u8,
    src_stride: usize,
    dst_ptr: *mut u8,
    width: usize,
    height: usize,
) {
    video::bgra_copy_opaque(src_ptr, src_stride, dst_ptr, width, height);
}

#[no_mangle]
pub unsafe extern "C" fn rise_sample_caption_luminance(
    pixels_ptr: *const u8,
    width: usize,
    height: usize,
    caption_left: f64,
    caption_width: f64,
    caption_height: f64,
    image_width: f64,
    image_height: f64,
    image_left: f64,
    image_top: f64,
    tint: f64,
) -> i32 {
    i32::from(video::sample_caption_needs_light_foreground(
        pixels_ptr,
        width,
        height,
        caption_left,
        caption_width,
        caption_height,
        image_width,
        image_height,
        image_left,
        image_top,
        tint,
    ))
}

#[no_mangle]
pub unsafe extern "C" fn rise_is_spherical_video_file(path_utf8: *const c_char) -> i32 {
    let Some(path_str) = cstr_to_str(path_utf8) else {
        return 0;
    };
    i32::from(spherical::is_spherical_file(Path::new(path_str)))
}

#[no_mangle]
pub unsafe extern "C" fn rise_is_spherical_video_bytes(
    data_ptr: *const u8,
    data_len: usize,
    extension_utf8: *const c_char,
) -> i32 {
    if data_ptr.is_null() || data_len == 0 {
        return 0;
    }
    let Some(ext) = cstr_to_str(extension_utf8) else {
        return 0;
    };
    let slice = std::slice::from_raw_parts(data_ptr, data_len);
    i32::from(spherical::is_spherical_bytes(slice, ext))
}

#[no_mangle]
pub unsafe extern "C" fn rise_album_match_key(
    input_utf8: *const c_char,
    out_buf: *mut u8,
    out_cap: usize,
) -> i32 {
    let text = cstr_to_str(input_utf8).unwrap_or("");
    let key = matching::album_match_key(text);
    let bytes = key.as_bytes();
    if bytes.len() > i32::MAX as usize {
        return -1;
    }
    if out_buf.is_null() || out_cap < bytes.len() {
        return -(bytes.len() as i32) - 1;
    }
    ptr::copy_nonoverlapping(bytes.as_ptr(), out_buf, bytes.len());
    bytes.len() as i32
}

#[no_mangle]
pub unsafe extern "C" fn rise_is_same_album(
    apple_album_utf8: *const c_char,
    youtube_album_utf8: *const c_char,
) -> i32 {
    let apple = cstr_to_str(apple_album_utf8).unwrap_or("");
    let youtube = cstr_to_str(youtube_album_utf8).unwrap_or("");
    i32::from(matching::is_same_album(apple, youtube))
}

#[no_mangle]
pub unsafe extern "C" fn rise_extract_dominant_bgra(
    pixels_ptr: *const u8,
    width: usize,
    height: usize,
    out_r: *mut u8,
    out_g: *mut u8,
    out_b: *mut u8,
) -> i32 {
    i32::from(video::extract_dominant_bgra(pixels_ptr, width, height, out_r, out_g, out_b))
}

#[no_mangle]
pub unsafe extern "C" fn rise_free_string(ptr_utf8: *mut c_char) {
    free_c_str(ptr_utf8);
}

#[no_mangle]
pub unsafe extern "C" fn rise_normalize_youtube_track(
    title_utf8: *const c_char,
    author_utf8: *const c_char,
    out_title: *mut *mut c_char,
    out_artist: *mut *mut c_char,
) {
    let title = cstr_to_str(title_utf8).unwrap_or("");
    let author = cstr_to_str(author_utf8).unwrap_or("");
    let (clean_title, clean_artist) = matching::normalize_youtube_track(title, author);
    if !out_title.is_null() {
        *out_title = to_c_str(Some(&clean_title));
    }
    if !out_artist.is_null() {
        *out_artist = to_c_str(Some(&clean_artist));
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_create() -> *mut PlaybackQueue {
    Box::into_raw(Box::new(PlaybackQueue::default()))
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_destroy(handle: *mut PlaybackQueue) {
    if !handle.is_null() {
        drop(Box::from_raw(handle));
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_count(handle: *const PlaybackQueue) -> usize {
    if handle.is_null() { 0 } else { (&*handle).count() }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_index(handle: *const PlaybackQueue) -> usize {
    if handle.is_null() { 0 } else { (&*handle).index() }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_set_index(handle: *mut PlaybackQueue, index: usize) {
    if !handle.is_null() {
        (&mut *handle).set_index(index);
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_replace(
    handle: *mut PlaybackQueue,
    paths: *const *const c_char,
    path_count: usize,
    index: usize,
) -> i32 {
    if handle.is_null() || paths.is_null() {
        return 0;
    }
    let mut vec = Vec::with_capacity(path_count);
    for i in 0..path_count {
        if let Some(s) = cstr_to_str(*paths.add(i)) {
            vec.push(s.to_owned());
        }
    }
    i32::from((&mut *handle).replace(vec, index))
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_remove_at(handle: *mut PlaybackQueue, position: usize) -> i32 {
    if handle.is_null() { 0 } else { i32::from((&mut *handle).remove_at(position)) }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_move(handle: *mut PlaybackQueue, from: usize, to: usize) {
    if !handle.is_null() {
        (&mut *handle).move_item(from, to);
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_clear(handle: *mut PlaybackQueue) {
    if !handle.is_null() {
        (&mut *handle).clear();
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_step_next(
    handle: *mut PlaybackQueue,
    repeat_all: u8,
    shuffling: u8,
) -> i32 {
    if handle.is_null() { 0 } else { i32::from((&mut *handle).step_next(repeat_all != 0, shuffling != 0)) }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_step_previous(
    handle: *mut PlaybackQueue,
    repeat_all: u8,
    shuffling: u8,
) -> i32 {
    if handle.is_null() { 0 } else { i32::from((&mut *handle).step_previous(repeat_all != 0, shuffling != 0)) }
}

#[no_mangle]
pub unsafe extern "C" fn rise_queue_next_index(
    handle: *const PlaybackQueue,
    repeat_all: u8,
    shuffling: u8,
) -> isize {
    if handle.is_null() { -1 } else { (&*handle).next_index(repeat_all != 0, shuffling != 0) }
}

#[no_mangle]
pub extern "C" fn rise_resolve_video_aspect(
    width: f64,
    height: f64,
    rotation: f64,
    reported_aspect: f64,
) -> f64 {
    video::resolve_video_aspect(width, height, rotation, reported_aspect)
}

#[no_mangle]
pub unsafe extern "C" fn rise_is_apple_music_url(url_utf8: *const c_char) -> i32 {
    let Some(url) = cstr_to_str(url_utf8) else {
        return 0;
    };
    i32::from(links::is_apple_music_url(url))
}

#[no_mangle]
pub unsafe extern "C" fn rise_apple_music_lookup_id(
    url_utf8: *const c_char,
    out_id: *mut *mut c_char,
) -> i32 {
    let Some(url) = cstr_to_str(url_utf8) else {
        return 0;
    };
    match links::try_get_apple_music_lookup_id(url) {
        Some(id) => {
            if !out_id.is_null() {
                *out_id = to_c_str(Some(id));
            }
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_parse_spotify_url(
    url_utf8: *const c_char,
    out_kind: *mut u8,
    out_id: *mut *mut c_char,
) -> i32 {
    let Some(url) = cstr_to_str(url_utf8) else {
        return 0;
    };
    match links::try_parse_spotify_url(url) {
        Some((kind, id)) => {
            if !out_kind.is_null() {
                *out_kind = kind as u8;
            }
            if !out_id.is_null() {
                *out_id = to_c_str(Some(id));
            }
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_is_enabled(value_utf8: *const c_char) -> i32 {
    let val = cstr_to_str(value_utf8).unwrap_or("");
    i32::from(mpv_rules::mpv_is_enabled(val))
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_parse_positive(value_utf8: *const c_char) -> f64 {
    let val = cstr_to_str(value_utf8).unwrap_or("");
    mpv_rules::mpv_parse_positive(val)
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_try_parse_finite(value_utf8: *const c_char, out_val: *mut f64) -> i32 {
    let val = cstr_to_str(value_utf8).unwrap_or("");
    match mpv_rules::mpv_try_parse_finite(val) {
        Some(v) => {
            if !out_val.is_null() {
                *out_val = v;
            }
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub extern "C" fn rise_next_repeat_mode(current: u8, queue_has_multiple: u8) -> u8 {
    let mode = match current {
        1 => mpv_rules::RepeatMode::All,
        2 => mpv_rules::RepeatMode::One,
        _ => mpv_rules::RepeatMode::Off,
    };
    mpv_rules::next_repeat_mode(mode, queue_has_multiple != 0) as u8
}

#[no_mangle]
pub extern "C" fn rise_toggled_fit_mode(current: u8) -> u8 {
    let mode = if current == 1 {
        mpv_rules::VideoFitMode::Fill
    } else {
        mpv_rules::VideoFitMode::Fit
    };
    mpv_rules::toggled_fit_mode(mode) as u8
}

#[no_mangle]
pub unsafe extern "C" fn rise_compute_cd_disc_id(
    lead_out_lba: i32,
    track_numbers: *const i32,
    track_start_lbas: *const i32,
    track_is_audio: *const u8,
    track_count: usize,
    out_id: *mut *mut c_char,
) -> i32 {
    if track_numbers.is_null() || track_start_lbas.is_null() || track_is_audio.is_null() || track_count == 0 {
        return 0;
    }
    let nums = std::slice::from_raw_parts(track_numbers, track_count);
    let lbas = std::slice::from_raw_parts(track_start_lbas, track_count);
    let audio = std::slice::from_raw_parts(track_is_audio, track_count);

    let mut tracks = Vec::with_capacity(track_count);
    for i in 0..track_count {
        tracks.push(cd::CdTocTrack {
            number: nums[i],
            start_lba: lbas[i],
            sector_count: 0,
            is_audio: audio[i] != 0,
        });
    }
    let toc = cd::CdToc {
        first_track: nums[0],
        last_track: nums[track_count - 1],
        lead_out_lba,
        tracks,
    };
    let id = cd::compute_musicbrainz_disc_id(&toc);
    if id.is_empty() {
        return 0;
    }
    if !out_id.is_null() {
        *out_id = to_c_str(Some(&id));
    }
    1
}

#[no_mangle]
pub extern "C" fn rise_clamp_sidebar_width(requested: f64, window_width: f64) -> f64 {
    layout::clamp_sidebar_width(requested, window_width)
}

#[no_mangle]
pub extern "C" fn rise_player_page_metrics(
    window_width: f64,
    column_width: f64,
) -> layout::PlayerPageMetrics {
    layout::player_page_metrics(window_width, column_width)
}

#[no_mangle]
pub extern "C" fn rise_detail_artwork_size(content_width: f64) -> f64 {
    layout::detail_artwork_size(content_width)
}

#[no_mangle]
pub extern "C" fn rise_should_reveal_controls(input: layout::ControlsRevealInput) -> i32 {
    i32::from(layout::should_reveal_controls(input))
}

#[no_mangle]
pub extern "C" fn rise_decide_controls_surface(
    has_media: u8,
    reveal: u8,
    surface_visible: u8,
    hiding: u8,
) -> u8 {
    layout::decide_controls_surface(
        has_media != 0,
        reveal != 0,
        surface_visible != 0,
        hiding != 0,
    ) as u8
}

#[no_mangle]
pub extern "C" fn rise_window_hover_is_inside(
    point_x: i32,
    point_y: i32,
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
) -> i32 {
    i32::from(layout::window_hover_is_inside(point_x, point_y, left, top, right, bottom))
}

#[no_mangle]
pub extern "C" fn rise_window_hover_within_leave_grace(
    left_timestamp: i64,
    now: i64,
    grace_ticks: i64,
) -> i32 {
    i32::from(layout::window_hover_within_leave_grace(left_timestamp, now, grace_ticks))
}

#[no_mangle]
pub extern "C" fn rise_spherical_view_look(
    view: spherical::SphericalViewState,
    yaw_degrees: f64,
    pitch_degrees: f64,
) -> spherical::SphericalViewState {
    spherical::spherical_view_look(view, yaw_degrees, pitch_degrees)
}

#[no_mangle]
pub extern "C" fn rise_spherical_view_zoom(
    view: spherical::SphericalViewState,
    fov_degrees: f64,
) -> spherical::SphericalViewState {
    spherical::spherical_view_zoom(view, fov_degrees)
}

#[no_mangle]
pub unsafe extern "C" fn rise_spherical_drag_delta(
    fov: f64,
    from_x: f64,
    from_y: f64,
    to_x: f64,
    to_y: f64,
    surface_width: f64,
    surface_height: f64,
    out_yaw: *mut f64,
    out_pitch: *mut f64,
) {
    let (yaw, pitch) = spherical::spherical_drag_delta(
        fov,
        from_x,
        from_y,
        to_x,
        to_y,
        surface_width,
        surface_height,
    );
    if !out_yaw.is_null() {
        *out_yaw = yaw;
    }
    if !out_pitch.is_null() {
        *out_pitch = pitch;
    }
}

#[no_mangle]
pub extern "C" fn rise_controls_lift_compact_card(revealed: u8, controls_height: f64, lift_gap: f64) -> f64 {
    layout::controls_lift_compact_card(revealed != 0, controls_height, lift_gap)
}

#[no_mangle]
pub extern "C" fn rise_controls_lift_music_card(revealed: u8, seek_slider_height: f64) -> f64 {
    layout::controls_lift_music_card(revealed != 0, seek_slider_height)
}

#[no_mangle]
pub extern "C" fn rise_controls_lift_should_animate(target: f64, last: f64) -> i32 {
    i32::from(layout::controls_lift_should_animate(target, last))
}

#[no_mangle]
pub extern "C" fn rise_place_seek_tooltip(
    slider_origin_x: f64,
    slider_origin_y: f64,
    slider_x: f64,
    tip_width: f64,
    tip_height: f64,
    window_width: f64,
) -> layout::SeekToolTipPosition {
    layout::place_seek_tooltip(slider_origin_x, slider_origin_y, slider_x, tip_width, tip_height, window_width)
}

#[no_mangle]
pub extern "C" fn rise_calculate_player_artwork_sizes(
    window_width: f64,
    window_height: f64,
) -> layout::PlayerArtworkSizes {
    layout::calculate_player_artwork_sizes(window_width, window_height)
}

#[no_mangle]
pub extern "C" fn rise_calculate_music_now_playing_layout(
    left_area_width: f64,
    available_height: f64,
    natural_info_width: f64,
    stacked_info_height: f64,
) -> layout::MusicNowPlayingLayoutResult {
    layout::calculate_music_now_playing_layout(
        left_area_width,
        available_height,
        natural_info_width,
        stacked_info_height,
    )
}

#[no_mangle]
pub unsafe extern "C" fn rise_render_playlist(
    format: u8,
    entries: *const *const c_char,
    entry_count: usize,
    description_utf8: *const c_char,
    out_text: *mut *mut c_char,
) -> i32 {
    if out_text.is_null() {
        return 0;
    }
    let fmt = match format {
        1 => playlists::PlaylistFormat::M3u8,
        2 => playlists::PlaylistFormat::Pls,
        3 => playlists::PlaylistFormat::Xspf,
        _ => playlists::PlaylistFormat::M3u,
    };
    let mut vec = Vec::with_capacity(entry_count);
    if !entries.is_null() {
        for i in 0..entry_count {
            if let Some(s) = cstr_to_str(*entries.add(i)) {
                vec.push(s);
            }
        }
    }
    let desc = cstr_to_str(description_utf8);
    let rendered = playlists::render(fmt, &vec, desc);
    *out_text = to_c_str(Some(&rendered));
    1
}

#[no_mangle]
pub extern "C" fn rise_transport_visible_controls(bar: u32, available: u32, in_queue_header: u32) -> u32 {
    transport_layout::visible_controls(bar, available, in_queue_header)
}

#[no_mangle]
pub unsafe extern "C" fn rise_calculate_transport_controls(
    available_width: f64,
    control_ids: *const u32,
    control_widths: *const f64,
    width_count: usize,
    fixed_right_width: f64,
    video: u8,
    layout_text_utf8: *const c_char,
    time_on_seek_bar: u8,
    shuffle_repeat_in_queue: u8,
) -> u32 {
    let layout_text = cstr_to_str(layout_text_utf8).unwrap_or("");
    let model = transport_layout::TransportLayoutModel::parse(layout_text);
    let mut pairs = Vec::with_capacity(width_count);
    if !control_ids.is_null() && !control_widths.is_null() {
        for i in 0..width_count {
            pairs.push((*control_ids.add(i), *control_widths.add(i)));
        }
    }
    transport_layout::calculate_transport_controls(
        available_width,
        &pairs,
        fixed_right_width,
        video != 0,
        &model,
        time_on_seek_bar != 0,
        shuffle_repeat_in_queue != 0,
    )
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_open(library_path_utf8: *const c_char) -> *mut mpv::MpvEngine {
    let Some(path) = cstr_to_str(library_path_utf8) else {
        return ptr::null_mut();
    };
    match mpv::MpvEngine::open(path) {
        Some(engine) => Box::into_raw(Box::new(engine)),
        None => ptr::null_mut(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_destroy(handle: *mut mpv::MpvEngine) {
    if !handle.is_null() {
        drop(Box::from_raw(handle));
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_command(
    handle: *mut mpv::MpvEngine,
    args: *const *const c_char,
    arg_count: usize,
) -> i32 {
    if handle.is_null() || args.is_null() || arg_count == 0 {
        return -1;
    }
    let mut vec = Vec::with_capacity(arg_count);
    for i in 0..arg_count {
        let Some(s) = cstr_to_str(*args.add(i)) else {
            return -1;
        };
        vec.push(s);
    }
    (*handle).command(&vec)
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_set_property_string(
    handle: *mut mpv::MpvEngine,
    name_utf8: *const c_char,
    value_utf8: *const c_char,
) -> i32 {
    if handle.is_null() {
        return -1;
    }
    let Some(name) = cstr_to_str(name_utf8) else {
        return -1;
    };
    let Some(value) = cstr_to_str(value_utf8) else {
        return -1;
    };
    (*handle).set_property_string(name, value)
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_get_property_string(
    handle: *mut mpv::MpvEngine,
    name_utf8: *const c_char,
    out_value: *mut *mut c_char,
) -> i32 {
    if handle.is_null() || out_value.is_null() {
        return 0;
    }
    *out_value = ptr::null_mut();
    let Some(name) = cstr_to_str(name_utf8) else {
        return 0;
    };
    let Some(val) = (*handle).get_property_string(name) else {
        return 0;
    };
    *out_value = to_c_str(Some(&val));
    i32::from(!(*out_value).is_null())
}

#[no_mangle]
pub unsafe extern "C" fn rise_mpv_wait_event(
    handle: *mut mpv::MpvEngine,
    timeout_seconds: f64,
    out_event_id: *mut i32,
    out_error: *mut i32,
) -> i32 {
    if handle.is_null() || out_event_id.is_null() || out_error.is_null() {
        return 0;
    }
    match (*handle).wait_event(timeout_seconds) {
        Some((id, err)) => {
            *out_event_id = id;
            *out_error = err;
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn rise_parse_apple_music_tracks_json(
    json_utf8: *const c_char,
    out_tracks_json: *mut *mut c_char,
) -> i32 {
    if out_tracks_json.is_null() {
        return 0;
    }
    *out_tracks_json = ptr::null_mut();
    let Some(json) = cstr_to_str(json_utf8) else {
        return 0;
    };
    let tracks = streaming::parse_apple_music_tracks(json);
    let Ok(serialized) = serde_json::to_string(&tracks) else {
        return 0;
    };
    *out_tracks_json = to_c_str(Some(&serialized));
    i32::from(!(*out_tracks_json).is_null())
}

#[no_mangle]
pub unsafe extern "C" fn rise_parse_spotify_embed_html_json(
    html_utf8: *const c_char,
    out_tracks_json: *mut *mut c_char,
) -> i32 {
    if out_tracks_json.is_null() {
        return 0;
    }
    *out_tracks_json = ptr::null_mut();
    let Some(html) = cstr_to_str(html_utf8) else {
        return 0;
    };
    let tracks = streaming::parse_spotify_embed_html(html);
    let Ok(serialized) = serde_json::to_string(&tracks) else {
        return 0;
    };
    *out_tracks_json = to_c_str(Some(&serialized));
    i32::from(!(*out_tracks_json).is_null())
}

#[no_mangle]
pub unsafe extern "C" fn rise_settings_load_json(
    path_utf8: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    if out_json.is_null() {
        return 0;
    }
    *out_json = ptr::null_mut();
    let settings = match cstr_to_str(path_utf8) {
        Some(path) => settings::PlayerSettings::load_or_default(Path::new(path)),
        None => settings::PlayerSettings::default(),
    };
    let Ok(serialized) = serde_json::to_string(&settings) else {
        return 0;
    };
    *out_json = to_c_str(Some(&serialized));
    i32::from(!(*out_json).is_null())
}

#[no_mangle]
pub unsafe extern "C" fn rise_settings_save_json(
    path_utf8: *const c_char,
    json_utf8: *const c_char,
) -> i32 {
    let Some(path) = cstr_to_str(path_utf8) else {
        return 0;
    };
    let Some(json) = cstr_to_str(json_utf8) else {
        return 0;
    };
    let Ok(parsed) = serde_json::from_str::<settings::PlayerSettings>(json) else {
        return 0;
    };
    i32::from(parsed.save_atomic(Path::new(path)).is_ok())
}

#[no_mangle]
pub unsafe extern "C" fn rise_parse_lrc_json(
    content_utf8: *const c_char,
    out_lines_json: *mut *mut c_char,
) -> i32 {
    if out_lines_json.is_null() {
        return 0;
    }
    *out_lines_json = ptr::null_mut();
    let Some(content) = cstr_to_str(content_utf8) else {
        return 0;
    };
    let lines = lyrics::parse_lrc(content);
    let Ok(serialized) = serde_json::to_string(&lines) else {
        return 0;
    };
    *out_lines_json = to_c_str(Some(&serialized));
    i32::from(!(*out_lines_json).is_null())
}

#[no_mangle]
pub unsafe extern "C" fn rise_classify_media_device(
    id_utf8: *const c_char,
    name_utf8: *const c_char,
    manufacturer_utf8: *const c_char,
    model_utf8: *const c_char,
    wpd_device_type: i32,
    is_mass_storage: u8,
    has_ipod_control: u8,
    out_kind: *mut u8,
) -> i32 {
    let id = cstr_to_str(id_utf8).unwrap_or("");
    let name = cstr_to_str(name_utf8).unwrap_or("");
    let manufacturer = cstr_to_str(manufacturer_utf8).unwrap_or("");
    let model = cstr_to_str(model_utf8).unwrap_or("");
    let wpd = if wpd_device_type >= 0 { Some(wpd_device_type as u32) } else { None };
    match devices::classify_media_device(
        id,
        name,
        manufacturer,
        model,
        &[],
        &[],
        wpd,
        is_mass_storage != 0,
        has_ipod_control != 0,
    ) {
        Some(kind) => {
            if !out_kind.is_null() {
                *out_kind = kind as u8;
            }
            1
        }
        None => 0,
    }
}
