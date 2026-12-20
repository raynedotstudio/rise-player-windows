pub mod library;
pub mod tags;

use crate::library::{IndexedItem, LibraryDb};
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
