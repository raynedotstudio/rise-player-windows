//! The persistent media library index: a SQLite cache of every playable file under the user's
//! library folders and its tags. Rescans re-read only files whose size or mtime changed.

use std::collections::{HashMap, HashSet};
use std::fs;
use std::io::Read;
use std::panic::{self, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use rayon::prelude::*;
use rusqlite::{params, Connection, OptionalExtension, Row};
use serde::Serialize;
use walkdir::WalkDir;

use crate::error::{CoreError, CoreResult};
use crate::media::formats::{extension_of, is_video_file};
use crate::media::tags::{is_supported_tag_extension, read_media_tags};

/// Bump when the table layout or the meaning of a column changes. The index is a cache, so an
/// older layout is dropped and rebuilt by the next scan rather than migrated.
const SCHEMA_VERSION: i32 = 2;
const SQLITE_MAGIC: &[u8; 16] = b"SQLite format 3\0";

/// One indexed media file. Times are Unix epoch milliseconds (UTC).
#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IndexedItem {
    pub path: String,
    pub name: String,
    pub extension: String,
    pub size_bytes: i64,
    pub modified_ms: i64,
    pub created_ms: i64,
    pub title: Option<String>,
    pub album: Option<String>,
    pub artist: Option<String>,
    pub genre: Option<String>,
    pub year: u32,
    pub duration_ms: i64,
    pub rating: Option<f64>,
    pub track_number: u32,
    /// Whether the file is a video, by its extension (the shared format table).
    pub is_video: bool,
}

/// What a scan changed.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ScanSummary {
    pub added: usize,
    pub updated: usize,
    pub removed: usize,
    /// Files found but unreadable (corrupt or unsupported containers); remembered so they are not
    /// re-parsed until they change.
    pub unreadable: usize,
}

impl ScanSummary {
    pub fn changed(&self) -> bool {
        self.added + self.updated + self.removed > 0
    }
}

/// A page of query results.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ItemPage {
    pub items: Vec<IndexedItem>,
    /// Matches across all pages.
    pub total: usize,
}

#[derive(Debug)]
pub struct LibraryIndex {
    conn: Connection,
}

impl LibraryIndex {
    /// Opens (creating if needed) the index at `db_path`. A non-SQLite file at that path, such as
    /// a legacy JSON cache, is replaced.
    pub fn open(db_path: &Path) -> CoreResult<Self> {
        if let Some(parent) = db_path.parent().filter(|p| !p.as_os_str().is_empty()) {
            fs::create_dir_all(parent).map_err(|e| CoreError::io(parent, e))?;
        }
        if is_foreign_file(db_path) {
            fs::remove_file(db_path).map_err(|e| CoreError::io(db_path, e))?;
        }

        let conn = Connection::open(db_path)?;
        conn.execute_batch(
            "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;",
        )?;
        let version: i32 = conn.query_row("PRAGMA user_version", [], |row| row.get(0))?;
        if version != SCHEMA_VERSION {
            conn.execute_batch(
                "DROP TABLE IF EXISTS media_items; DROP TABLE IF EXISTS skipped_files; DROP TABLE IF EXISTS meta;",
            )?;
        }
        conn.execute_batch(&format!(
            "CREATE TABLE IF NOT EXISTS media_items (
                 path_key TEXT PRIMARY KEY,
                 path TEXT NOT NULL,
                 name TEXT NOT NULL,
                 extension TEXT NOT NULL,
                 size_bytes INTEGER NOT NULL,
                 modified_ms INTEGER NOT NULL,
                 created_ms INTEGER NOT NULL,
                 title TEXT,
                 album TEXT,
                 artist TEXT,
                 genre TEXT,
                 year INTEGER NOT NULL DEFAULT 0,
                 duration_ms INTEGER NOT NULL DEFAULT 0,
                 rating REAL,
                 track_number INTEGER NOT NULL DEFAULT 0
             );
             CREATE INDEX IF NOT EXISTS idx_media_name ON media_items(name COLLATE NOCASE);
             CREATE TABLE IF NOT EXISTS unreadable_files (
                 path_key TEXT PRIMARY KEY,
                 size_bytes INTEGER NOT NULL,
                 modified_ms INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value INTEGER NOT NULL);
             PRAGMA user_version = {SCHEMA_VERSION};"
        ))?;
        Ok(Self { conn })
    }

    /// When the last scan that changed anything finished (Unix ms), if one ever has.
    pub fn last_indexed_ms(&self) -> CoreResult<Option<i64>> {
        Ok(self
            .conn
            .query_row(
                "SELECT value FROM meta WHERE key = 'last_indexed_ms'",
                [],
                |row| row.get(0),
            )
            .optional()?)
    }

    /// Returns items ordered by file name. `limit == 0` means no limit. A non-blank `search`
    /// keeps items whose name, title, album or artist contains it (case-insensitive, literal).
    pub fn query(&self, offset: usize, limit: usize, search: Option<&str>) -> CoreResult<ItemPage> {
        const COLUMNS: &str =
            "path, name, extension, size_bytes, modified_ms, created_ms, title, album, artist,
                               genre, year, duration_ms, rating, track_number";
        const FILTER: &str = "name LIKE ?1 ESCAPE '\\' OR title LIKE ?1 ESCAPE '\\'
                              OR album LIKE ?1 ESCAPE '\\' OR artist LIKE ?1 ESCAPE '\\'";

        let pattern = search
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(|s| format!("%{}%", escape_like(s)));
        let limit = if limit == 0 {
            -1
        } else {
            i64::try_from(limit).unwrap_or(i64::MAX)
        };
        let offset = i64::try_from(offset).unwrap_or(i64::MAX);

        let (total, items) = match &pattern {
            Some(pattern) => {
                let total: i64 = self.conn.query_row(
                    &format!("SELECT COUNT(*) FROM media_items WHERE {FILTER}"),
                    [pattern],
                    |r| r.get(0),
                )?;
                let mut stmt = self.conn.prepare_cached(&format!(
                    "SELECT {COLUMNS} FROM media_items WHERE {FILTER} ORDER BY name COLLATE NOCASE LIMIT ?2 OFFSET ?3"
                ))?;
                let items = stmt
                    .query_map(params![pattern, limit, offset], item_from_row)?
                    .collect::<Result<_, _>>()?;
                (total, items)
            }
            None => {
                let total: i64 =
                    self.conn
                        .query_row("SELECT COUNT(*) FROM media_items", [], |r| r.get(0))?;
                let mut stmt = self.conn.prepare_cached(&format!(
                    "SELECT {COLUMNS} FROM media_items ORDER BY name COLLATE NOCASE LIMIT ?1 OFFSET ?2"
                ))?;
                let items = stmt
                    .query_map(params![limit, offset], item_from_row)?
                    .collect::<Result<_, _>>()?;
                (total, items)
            }
        };
        Ok(ItemPage {
            items,
            total: usize::try_from(total).unwrap_or(0),
        })
    }

    /// Walks `folders` for files with one of `extensions` (lowercase, leading dot), reads tags of
    /// new or changed files in parallel, and drops entries for files that disappeared.
    pub fn scan(&mut self, folders: &[String], extensions: &[String]) -> CoreResult<ScanSummary> {
        let allowed: HashSet<String> = extensions
            .iter()
            .map(|e| e.to_ascii_lowercase())
            .filter(|e| is_supported_tag_extension(e))
            .collect();

        let known_items =
            self.load_stamps("SELECT path_key, size_bytes, modified_ms FROM media_items")?;
        let known_unreadable =
            self.load_stamps("SELECT path_key, size_bytes, modified_ms FROM unreadable_files")?;
        let found = discover(folders, &allowed);

        let outcomes: Vec<Outcome> = found
            .par_iter()
            .filter(|file| {
                let stamp = file.stamp();
                known_items.get(&file.key) != Some(&stamp)
                    && known_unreadable.get(&file.key) != Some(&stamp)
            })
            .map(|file| file.read(known_items.contains_key(&file.key)))
            .collect();

        let present: HashSet<&str> = found.iter().map(|f| f.key.as_str()).collect();
        let removed_items: Vec<&String> = known_items
            .keys()
            .filter(|k| !present.contains(k.as_str()))
            .collect();
        let removed_unreadable: Vec<&String> = known_unreadable
            .keys()
            .filter(|k| !present.contains(k.as_str()))
            .collect();

        self.store(&outcomes, &removed_items, &removed_unreadable)
    }

    /// Reads the tags of files again that have just been edited, without walking the folders. Files
    /// that are not in the index are passed over.
    pub fn refresh(&mut self, paths: &[String]) -> CoreResult<ScanSummary> {
        let known = self.load_stamps(
            "SELECT path_key, size_bytes, modified_ms FROM media_items
             UNION SELECT path_key, size_bytes, modified_ms FROM unreadable_files",
        )?;
        let outcomes: Vec<Outcome> = paths
            .iter()
            .map(PathBuf::from)
            .filter(|path| known.contains_key(&path_key(&path.to_string_lossy())))
            .filter_map(|path| {
                let meta = path.metadata().ok()?;
                Some(FoundFile::new(path, &meta).read(true))
            })
            .collect();
        self.store(&outcomes, &[], &[])
    }

    fn store(
        &mut self,
        outcomes: &[Outcome],
        removed_items: &[&String],
        removed_unreadable: &[&String],
    ) -> CoreResult<ScanSummary> {
        let mut summary = ScanSummary {
            removed: removed_items.len(),
            ..ScanSummary::default()
        };
        if outcomes.is_empty() && removed_items.is_empty() && removed_unreadable.is_empty() {
            return Ok(summary);
        }

        let tx = self.conn.transaction()?;
        {
            let mut upsert_item = tx.prepare(
                "INSERT OR REPLACE INTO media_items (path_key, path, name, extension, size_bytes, modified_ms,
                     created_ms, title, album, artist, genre, year, duration_ms, rating, track_number)
                 VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15)",
            )?;
            let mut upsert_unreadable =
                tx.prepare("INSERT OR REPLACE INTO unreadable_files (path_key, size_bytes, modified_ms) VALUES (?1, ?2, ?3)")?;
            let mut delete_item = tx.prepare("DELETE FROM media_items WHERE path_key = ?1")?;
            let mut delete_unreadable =
                tx.prepare("DELETE FROM unreadable_files WHERE path_key = ?1")?;

            for outcome in outcomes {
                match outcome {
                    Outcome::Indexed { item, existed } => {
                        let key = path_key(&item.path);
                        delete_unreadable.execute([&key])?;
                        upsert_item.execute(params![
                            key,
                            item.path,
                            item.name,
                            item.extension,
                            item.size_bytes,
                            item.modified_ms,
                            item.created_ms,
                            item.title,
                            item.album,
                            item.artist,
                            item.genre,
                            item.year,
                            item.duration_ms,
                            item.rating,
                            item.track_number,
                        ])?;
                        if *existed {
                            summary.updated += 1;
                        } else {
                            summary.added += 1;
                        }
                    }
                    Outcome::Unreadable {
                        key,
                        stamp,
                        existed,
                    } => {
                        if delete_item.execute([key])? > 0 && *existed {
                            summary.removed += 1;
                        }
                        upsert_unreadable.execute(params![key, stamp.0, stamp.1])?;
                        summary.unreadable += 1;
                    }
                }
            }
            for key in removed_items {
                delete_item.execute([key])?;
            }
            for key in removed_unreadable {
                delete_unreadable.execute([key])?;
            }
            if summary.changed() {
                tx.execute(
                    "INSERT OR REPLACE INTO meta (key, value) VALUES ('last_indexed_ms', ?1)",
                    [unix_ms(SystemTime::now())],
                )?;
            }
        }
        tx.commit()?;
        Ok(summary)
    }

    fn load_stamps(&self, sql: &str) -> CoreResult<HashMap<String, Stamp>> {
        let mut stmt = self.conn.prepare(sql)?;
        let rows = stmt.query_map([], |row| {
            Ok((row.get::<_, String>(0)?, (row.get(1)?, row.get(2)?)))
        })?;
        Ok(rows.collect::<Result<_, _>>()?)
    }
}

/// `(size_bytes, modified_ms)`: a file is re-read only when this changes.
type Stamp = (i64, i64);

enum Outcome {
    Indexed {
        item: IndexedItem,
        existed: bool,
    },
    Unreadable {
        key: String,
        stamp: Stamp,
        existed: bool,
    },
}

struct FoundFile {
    path: PathBuf,
    key: String,
    size_bytes: i64,
    modified_ms: i64,
    created_ms: i64,
}

impl FoundFile {
    fn new(path: PathBuf, meta: &std::fs::Metadata) -> Self {
        let modified_ms = meta.modified().map(unix_ms).unwrap_or(0);
        Self {
            key: path_key(&path.to_string_lossy()),
            path,
            size_bytes: i64::try_from(meta.len()).unwrap_or(i64::MAX),
            modified_ms,
            created_ms: meta.created().map(unix_ms).unwrap_or(modified_ms),
        }
    }

    /// `existed` says whether the index already has the file.
    fn read(&self, existed: bool) -> Outcome {
        // lofty parses untrusted bytes; a panic in one file must not take down the scan.
        let tags = panic::catch_unwind(AssertUnwindSafe(|| read_media_tags(&self.path, false)))
            .ok()
            .flatten();
        match tags {
            Some(tags) => Outcome::Indexed {
                item: self.to_item(tags),
                existed,
            },
            None => Outcome::Unreadable {
                key: self.key.clone(),
                stamp: self.stamp(),
                existed,
            },
        }
    }

    fn stamp(&self) -> Stamp {
        (self.size_bytes, self.modified_ms)
    }

    fn to_item(&self, tags: crate::media::tags::MediaTags) -> IndexedItem {
        let path = self.path.to_string_lossy().into_owned();
        let is_video = is_video_file(&path);
        IndexedItem {
            name: self
                .path
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or_default(),
            extension: self
                .path
                .extension()
                .map(|e| format!(".{}", e.to_string_lossy()))
                .unwrap_or_default(),
            path,
            size_bytes: self.size_bytes,
            modified_ms: self.modified_ms,
            created_ms: self.created_ms,
            title: tags.title,
            album: tags.album,
            artist: tags.artist,
            genre: tags.genre,
            year: tags.year,
            duration_ms: i64::try_from(tags.duration_ms).unwrap_or(i64::MAX),
            rating: tags.rating,
            track_number: tags.track_number,
            is_video,
        }
    }
}

fn discover(folders: &[String], allowed: &HashSet<String>) -> Vec<FoundFile> {
    let mut seen = HashSet::new();
    let mut found = Vec::new();
    for folder in folders.iter().map(Path::new).filter(|f| f.is_dir()) {
        for entry in WalkDir::new(folder)
            .follow_links(false)
            .into_iter()
            .filter_map(Result::ok)
        {
            if !entry.file_type().is_file()
                || !allowed.contains(&extension_of(&entry.path().to_string_lossy()))
            {
                continue;
            }
            let key = path_key(&entry.path().to_string_lossy());
            if !seen.insert(key) {
                continue;
            }
            let Ok(meta) = entry.metadata() else { continue };
            found.push(FoundFile::new(entry.into_path(), &meta));
        }
    }
    found
}

fn item_from_row(row: &Row<'_>) -> rusqlite::Result<IndexedItem> {
    Ok(IndexedItem {
        path: row.get(0)?,
        name: row.get(1)?,
        extension: row.get(2)?,
        size_bytes: row.get(3)?,
        modified_ms: row.get(4)?,
        created_ms: row.get(5)?,
        title: row.get(6)?,
        album: row.get(7)?,
        artist: row.get(8)?,
        genre: row.get(9)?,
        year: row.get(10)?,
        duration_ms: row.get(11)?,
        rating: row.get(12)?,
        track_number: row.get(13)?,
        is_video: is_video_file(&row.get::<_, String>(0)?),
    })
}

/// Identity of a path in the index: case-folded where the platform's file systems usually are
/// case-insensitive, so `Song.mp3` and `song.MP3` are one file there and two elsewhere.
fn path_key(path: &str) -> String {
    if cfg!(any(windows, target_os = "macos", target_os = "ios")) {
        path.to_lowercase()
    } else {
        path.to_owned()
    }
}

fn escape_like(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for ch in text.chars() {
        if matches!(ch, '%' | '_' | '\\') {
            out.push('\\');
        }
        out.push(ch);
    }
    out
}

fn unix_ms(time: SystemTime) -> i64 {
    match time.duration_since(UNIX_EPOCH) {
        Ok(after) => i64::try_from(after.as_millis()).unwrap_or(i64::MAX),
        Err(before) => -i64::try_from(before.duration().as_millis()).unwrap_or(i64::MAX),
    }
}

/// True for a non-empty file that is not a SQLite database (an empty file is a valid new one).
fn is_foreign_file(path: &Path) -> bool {
    let Ok(mut file) = fs::File::open(path) else {
        return false;
    };
    let mut header = [0u8; 16];
    match file.read(&mut header) {
        Ok(0) | Err(_) => false,
        Ok(n) => n < header.len() || &header != SQLITE_MAGIC,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let dir =
            std::env::temp_dir().join(format!("rise_core_index_{name}_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).expect("temp dir");
        dir
    }

    /// A minimal valid MPEG-1 Layer III stream (20 silent frames).
    fn write_mp3(path: &Path) {
        let mut frame = [0u8; 417];
        frame[..4].copy_from_slice(&[0xFF, 0xFB, 0x90, 0x00]);
        fs::write(path, frame.repeat(20)).expect("write mp3");
    }

    fn exts() -> Vec<String> {
        vec![".mp3".to_owned(), ".m4a".to_owned()]
    }

    #[test]
    fn scan_indexes_skips_corrupt_files_and_is_incremental() {
        let root = temp_dir("scan");
        let media = root.join("media");
        fs::create_dir_all(media.join("nested")).expect("dirs");
        write_mp3(&media.join("song.mp3"));
        write_mp3(&media.join("nested").join("clip.MP3"));
        fs::write(media.join("bad.m4a"), b"not-a-valid-mp4").expect("bad");
        fs::write(media.join("notes.txt"), b"").expect("notes");
        let folders = vec![media.to_string_lossy().into_owned()];

        let mut index = LibraryIndex::open(&root.join("library.db")).expect("open");
        assert_eq!(index.last_indexed_ms().expect("meta"), None);

        let first = index.scan(&folders, &exts()).expect("scan");
        assert_eq!((first.added, first.unreadable, first.removed), (2, 1, 0));
        assert!(index.last_indexed_ms().expect("meta").is_some());
        let page = index.query(0, 0, None).expect("query");
        assert_eq!(page.total, 2);
        assert_eq!(
            page.items
                .iter()
                .map(|i| i.name.as_str())
                .collect::<Vec<_>>(),
            ["clip.MP3", "song.mp3"]
        );
        assert!(page.items.iter().all(|i| i.created_ms > 0));

        assert!(
            !index.scan(&folders, &exts()).expect("rescan").changed(),
            "unchanged files are not re-read"
        );

        fs::remove_file(media.join("song.mp3")).expect("delete");
        let removed = index.scan(&folders, &exts()).expect("scan after delete");
        assert_eq!(removed.removed, 1);
        assert_eq!(index.query(0, 0, None).expect("query").total, 1);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn search_is_paged_and_treats_wildcards_literally() {
        let root = temp_dir("search");
        for name in ["100% hits.mp3", "1000 hits.mp3", "a_b.mp3", "axb.mp3"] {
            write_mp3(&root.join(name));
        }
        let mut index = LibraryIndex::open(&root.join("db").join("library.db")).expect("open");
        index
            .scan(&[root.to_string_lossy().into_owned()], &exts())
            .expect("scan");

        assert_eq!(index.query(0, 0, Some("100%")).expect("q").total, 1);
        assert_eq!(index.query(0, 0, Some("a_b")).expect("q").total, 1);
        let page = index
            .query(1, 2, Some("  "))
            .expect("blank search lists everything");
        assert_eq!((page.total, page.items.len()), (4, 2));

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn replaces_legacy_json_cache_but_keeps_an_empty_file() {
        let root = temp_dir("legacy");
        let legacy = root.join("library-index.json");
        fs::write(&legacy, br#"{"items":[]}"#).expect("legacy");
        LibraryIndex::open(&legacy).expect("open over legacy json");
        let mut header = [0u8; 16];
        fs::File::open(&legacy)
            .and_then(|mut f| f.read_exact(&mut header))
            .expect("read header");
        assert_eq!(&header, SQLITE_MAGIC);

        let empty = root.join("empty.db");
        fs::write(&empty, b"").expect("empty");
        assert!(!is_foreign_file(&empty));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn older_schema_is_rebuilt() {
        let root = temp_dir("schema");
        let db = root.join("library.db");
        {
            let conn = Connection::open(&db).expect("conn");
            conn.execute_batch(
                "CREATE TABLE media_items (path TEXT PRIMARY KEY); PRAGMA user_version = 1;",
            )
            .expect("old schema");
        }
        let index = LibraryIndex::open(&db).expect("open");
        assert_eq!(index.query(0, 0, None).expect("query").total, 0);
        let _ = fs::remove_dir_all(&root);
    }
}
