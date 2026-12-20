use crate::tags::{is_supported_tag_extension, read_media_tags};
use rayon::prelude::*;
use rusqlite::{params, Connection};
use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};
use walkdir::WalkDir;

#[derive(Debug, Clone)]
pub struct IndexedItem {
    pub path: String,
    pub name: String,
    pub extension: String,
    pub size_bytes: i64,
    pub modified_ticks: i64,
    pub created_ticks: i64,
    pub title: Option<String>,
    pub album: Option<String>,
    pub artist: Option<String>,
    pub genre: Option<String>,
    pub year: u32,
    pub duration_ms: i64,
    pub rating: Option<f64>,
    pub track_number: u32,
}

#[derive(Debug, Clone, Copy)]
struct CachedFileMeta {
    size_bytes: i64,
    modified_ticks: i64,
}

pub struct LibraryDb {
    conn: Connection,
}

/// Converts a `SystemTime` to .NET UTC ticks (100ns intervals since 0001-01-01).
fn system_time_to_dotnet_ticks(time: SystemTime) -> i64 {
    const TICKS_AT_UNIX_EPOCH: i64 = 621_355_968_000_000_000;
    match time.duration_since(UNIX_EPOCH) {
        Ok(d) => {
            let secs = d.as_secs() as i64;
            let subsec_ticks = (d.subsec_nanos() / 100) as i64;
            TICKS_AT_UNIX_EPOCH + secs * 10_000_000 + subsec_ticks
        }
        Err(_) => TICKS_AT_UNIX_EPOCH,
    }
}

fn now_dotnet_ticks() -> i64 {
    system_time_to_dotnet_ticks(SystemTime::now())
}

impl LibraryDb {
    pub fn open(db_path: &Path) -> rusqlite::Result<Self> {
        if let Some(parent) = db_path.parent() {
            if !parent.as_os_str().is_empty() {
                let _ = fs::create_dir_all(parent);
            }
        }
        // Migrate/replace legacy non-SQLite cache files (e.g. old library-index.json) transparently.
        if db_path.exists() {
            use std::io::Read;
            let mut header = [0u8; 16];
            let is_sqlite = fs::File::open(db_path)
                .and_then(|mut f| f.read_exact(&mut header))
                .map(|_| &header == b"SQLite format 3\0")
                .unwrap_or(false);
            if !is_sqlite {
                let _ = fs::remove_file(db_path);
            }
        }
        let conn = Connection::open(db_path)?;
        conn.execute_batch(
            "PRAGMA journal_mode = WAL;
             PRAGMA synchronous = NORMAL;
             PRAGMA temp_store = MEMORY;
             CREATE TABLE IF NOT EXISTS media_items (
                 path TEXT PRIMARY KEY,
                 name TEXT NOT NULL,
                 extension TEXT NOT NULL,
                 size_bytes INTEGER NOT NULL,
                 modified_ticks INTEGER NOT NULL,
                 created_ticks INTEGER NOT NULL,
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
             CREATE INDEX IF NOT EXISTS idx_media_album ON media_items(album COLLATE NOCASE);
             CREATE INDEX IF NOT EXISTS idx_media_artist ON media_items(artist COLLATE NOCASE);
             CREATE TABLE IF NOT EXISTS skipped_files (
                 path TEXT PRIMARY KEY,
                 size_bytes INTEGER NOT NULL,
                 modified_ticks INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS meta (
                 key TEXT PRIMARY KEY,
                 value TEXT NOT NULL
             );",
        )?;
        Ok(Self { conn })
    }

    pub fn last_indexed_ticks(&self) -> Option<i64> {
        self.conn
            .query_row(
                "SELECT value FROM meta WHERE key = 'last_indexed_ticks'",
                [],
                |row| row.get::<_, String>(0),
            )
            .ok()
            .and_then(|s| s.parse::<i64>().ok())
    }

    pub fn query_items(
        &self,
        offset: usize,
        limit: usize,
        search: Option<&str>,
    ) -> rusqlite::Result<(Vec<IndexedItem>, usize)> {
        let term = search.map(str::trim).filter(|s| !s.is_empty());

        let total: i64 = if let Some(q) = term {
            let pattern = format!("%{q}%");
            self.conn.query_row(
                "SELECT COUNT(*) FROM media_items
                 WHERE name LIKE ?1 OR IFNULL(title,'') LIKE ?1 OR IFNULL(album,'') LIKE ?1 OR IFNULL(artist,'') LIKE ?1",
                params![pattern],
                |r| r.get(0),
            )?
        } else {
            self.conn
                .query_row("SELECT COUNT(*) FROM media_items", [], |r| r.get(0))?
        };

        let limit_sql = if limit == 0 { -1i64 } else { limit as i64 };
        let offset_sql = offset as i64;

        let mut items = Vec::new();
        let sql_filtered = "SELECT path, name, extension, size_bytes, modified_ticks, created_ticks,
                                   title, album, artist, genre, year, duration_ms, rating, track_number
                            FROM media_items
                            WHERE name LIKE ?1 OR IFNULL(title,'') LIKE ?1 OR IFNULL(album,'') LIKE ?1 OR IFNULL(artist,'') LIKE ?1
                            ORDER BY name COLLATE NOCASE ASC
                            LIMIT ?2 OFFSET ?3";
        let sql_all = "SELECT path, name, extension, size_bytes, modified_ticks, created_ticks,
                              title, album, artist, genre, year, duration_ms, rating, track_number
                       FROM media_items
                       ORDER BY name COLLATE NOCASE ASC
                       LIMIT ?1 OFFSET ?2";

        let map_row = |row: &rusqlite::Row<'_>| -> rusqlite::Result<IndexedItem> {
            Ok(IndexedItem {
                path: row.get(0)?,
                name: row.get(1)?,
                extension: row.get(2)?,
                size_bytes: row.get(3)?,
                modified_ticks: row.get(4)?,
                created_ticks: row.get(5)?,
                title: row.get(6)?,
                album: row.get(7)?,
                artist: row.get(8)?,
                genre: row.get(9)?,
                year: row.get::<_, i64>(10)? as u32,
                duration_ms: row.get(11)?,
                rating: row.get(12)?,
                track_number: row.get::<_, i64>(13)? as u32,
            })
        };

        if let Some(q) = term {
            let pattern = format!("%{q}%");
            let mut stmt = self.conn.prepare(sql_filtered)?;
            let rows = stmt.query_map(params![pattern, limit_sql, offset_sql], map_row)?;
            for row in rows {
                items.push(row?);
            }
        } else {
            let mut stmt = self.conn.prepare(sql_all)?;
            let rows = stmt.query_map(params![limit_sql, offset_sql], map_row)?;
            for row in rows {
                items.push(row?);
            }
        }

        Ok((items, total.max(0) as usize))
    }

    pub fn scan(&mut self, folders: &[String], extensions: &[String]) -> rusqlite::Result<bool> {
        let allowed_ext: HashSet<String> = extensions
            .iter()
            .map(|e| e.to_ascii_lowercase())
            .collect();

        // Load existing cached metadata maps so unchanged files are not re-parsed.
        let mut prev_items: HashMap<String, CachedFileMeta> = HashMap::new();
        {
            let mut stmt = self
                .conn
                .prepare("SELECT path, size_bytes, modified_ticks FROM media_items")?;
            let rows = stmt.query_map([], |row| {
                Ok((
                    row.get::<_, String>(0)?,
                    CachedFileMeta {
                        size_bytes: row.get(1)?,
                        modified_ticks: row.get(2)?,
                    },
                ))
            })?;
            for row in rows {
                let (k, v) = row?;
                prev_items.insert(k.to_ascii_lowercase(), v);
            }
        }

        let mut prev_skipped: HashMap<String, CachedFileMeta> = HashMap::new();
        {
            let mut stmt = self
                .conn
                .prepare("SELECT path, size_bytes, modified_ticks FROM skipped_files")?;
            let rows = stmt.query_map([], |row| {
                Ok((
                    row.get::<_, String>(0)?,
                    CachedFileMeta {
                        size_bytes: row.get(1)?,
                        modified_ticks: row.get(2)?,
                    },
                ))
            })?;
            for row in rows {
                let (k, v) = row?;
                prev_skipped.insert(k.to_ascii_lowercase(), v);
            }
        }

        // Collect unique candidate files across all folders.
        let mut seen_paths: HashSet<String> = HashSet::new();
        struct DiscoveredFile {
            path: PathBuf,
            path_str: String,
            name: String,
            ext: String,
            size_bytes: i64,
            modified_ticks: i64,
            created_ticks: i64,
        }
        let mut discovered = Vec::new();

        for folder in folders {
            let folder_path = Path::new(folder);
            if !folder_path.is_dir() {
                continue;
            }
            for entry in WalkDir::new(folder_path).follow_links(false).into_iter().flatten() {
                if !entry.file_type().is_file() {
                    continue;
                }
                let path = entry.path();
                let Some(ext_os) = path.extension().and_then(|e| e.to_str()) else {
                    continue;
                };
                let ext = format!(".{ext_os}");
                let ext_lower = ext.to_ascii_lowercase();
                if !allowed_ext.contains(&ext_lower) || !is_supported_tag_extension(&ext_lower) {
                    continue;
                }

                let path_str = path.to_string_lossy().into_owned();
                let key = path_str.to_ascii_lowercase();
                if !seen_paths.insert(key) {
                    continue;
                }

                let Ok(meta) = entry.metadata() else {
                    continue;
                };
                let size_bytes = meta.len() as i64;
                let modified_ticks = meta
                    .modified()
                    .map(system_time_to_dotnet_ticks)
                    .unwrap_or_else(|_| now_dotnet_ticks());
                let created_ticks = meta
                    .created()
                    .map(system_time_to_dotnet_ticks)
                    .unwrap_or(modified_ticks);
                let name = path
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or_default()
                    .to_owned();

                discovered.push(DiscoveredFile {
                    path: path.to_path_buf(),
                    path_str,
                    name,
                    ext,
                    size_bytes,
                    modified_ticks,
                    created_ticks,
                });
            }
        }

        enum ScanOutcome {
            UnchangedItem(String),
            UnchangedSkipped(String),
            NewItem(IndexedItem),
            NewSkipped(String, i64, i64),
        }

        let outcomes: Vec<ScanOutcome> = discovered
            .into_par_iter()
            .map(|file| {
                let key = file.path_str.to_ascii_lowercase();
                if let Some(prev) = prev_items.get(&key) {
                    if prev.size_bytes == file.size_bytes && prev.modified_ticks == file.modified_ticks {
                        return ScanOutcome::UnchangedItem(file.path_str);
                    }
                }
                if let Some(prev) = prev_skipped.get(&key) {
                    if prev.size_bytes == file.size_bytes && prev.modified_ticks == file.modified_ticks {
                        return ScanOutcome::UnchangedSkipped(file.path_str);
                    }
                }

                match read_media_tags(&file.path, false) {
                    Some(tags) => ScanOutcome::NewItem(IndexedItem {
                        path: file.path_str,
                        name: file.name,
                        extension: file.ext,
                        size_bytes: file.size_bytes,
                        modified_ticks: file.modified_ticks,
                        created_ticks: file.created_ticks,
                        title: tags.title,
                        album: tags.album,
                        artist: tags.artist,
                        genre: tags.genre,
                        year: tags.year,
                        duration_ms: tags.duration_ms as i64,
                        rating: tags.rating,
                        track_number: tags.track_number,
                    }),
                    None => ScanOutcome::NewSkipped(
                        file.path_str,
                        file.size_bytes,
                        file.modified_ticks,
                    ),
                }
            })
            .collect();

        let mut kept_count = 0usize;
        let mut any_new_or_modified = false;

        for outcome in &outcomes {
            match outcome {
                ScanOutcome::UnchangedItem(_) | ScanOutcome::UnchangedSkipped(_) => {
                    kept_count += 1;
                }
                ScanOutcome::NewItem(_) | ScanOutcome::NewSkipped(_, _, _) => {
                    any_new_or_modified = true;
                }
            }
        }

        let total_prev = prev_items.len() + prev_skipped.len();
        let has_removals = kept_count != total_prev && !any_new_or_modified
            || outcomes.len() != total_prev;
        let changed = any_new_or_modified || has_removals;

        if !changed {
            return Ok(false);
        }

        let mut active_keys: HashSet<String> = HashSet::with_capacity(outcomes.len());
        let tx = self.conn.transaction()?;
        {
            let mut upsert_item = tx.prepare(
                "INSERT INTO media_items (path, name, extension, size_bytes, modified_ticks, created_ticks,
                                          title, album, artist, genre, year, duration_ms, rating, track_number)
                 VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14)
                 ON CONFLICT(path) DO UPDATE SET
                     name = excluded.name,
                     extension = excluded.extension,
                     size_bytes = excluded.size_bytes,
                     modified_ticks = excluded.modified_ticks,
                     created_ticks = excluded.created_ticks,
                     title = excluded.title,
                     album = excluded.album,
                     artist = excluded.artist,
                     genre = excluded.genre,
                     year = excluded.year,
                     duration_ms = excluded.duration_ms,
                     rating = excluded.rating,
                     track_number = excluded.track_number",
            )?;
            let mut upsert_skip = tx.prepare(
                "INSERT INTO skipped_files (path, size_bytes, modified_ticks)
                 VALUES (?1, ?2, ?3)
                 ON CONFLICT(path) DO UPDATE SET
                     size_bytes = excluded.size_bytes,
                     modified_ticks = excluded.modified_ticks",
            )?;
            let mut del_item = tx.prepare("DELETE FROM media_items WHERE path = ?1")?;
            let mut del_skip = tx.prepare("DELETE FROM skipped_files WHERE path = ?1")?;

            for outcome in outcomes {
                match outcome {
                    ScanOutcome::UnchangedItem(p) | ScanOutcome::UnchangedSkipped(p) => {
                        active_keys.insert(p.to_ascii_lowercase());
                    }
                    ScanOutcome::NewItem(item) => {
                        active_keys.insert(item.path.to_ascii_lowercase());
                        del_skip.execute(params![item.path])?;
                        upsert_item.execute(params![
                            item.path,
                            item.name,
                            item.extension,
                            item.size_bytes,
                            item.modified_ticks,
                            item.created_ticks,
                            item.title,
                            item.album,
                            item.artist,
                            item.genre,
                            item.year as i64,
                            item.duration_ms,
                            item.rating,
                            item.track_number as i64,
                        ])?;
                    }
                    ScanOutcome::NewSkipped(path, size_bytes, modified_ticks) => {
                        active_keys.insert(path.to_ascii_lowercase());
                        del_item.execute(params![path])?;
                        upsert_skip.execute(params![path, size_bytes, modified_ticks])?;
                    }
                }
            }

            // Remove entries that no longer exist on disk or are outside the configured folders.
            for old_key in prev_items.keys().chain(prev_skipped.keys()) {
                if !active_keys.contains(old_key) {
                    // Case-insensitive delete for removed paths.
                    tx.execute("DELETE FROM media_items WHERE lower(path) = ?1", params![old_key])?;
                    tx.execute("DELETE FROM skipped_files WHERE lower(path) = ?1", params![old_key])?;
                }
            }

            let now = now_dotnet_ticks().to_string();
            tx.execute(
                "INSERT INTO meta (key, value) VALUES ('last_indexed_ticks', ?1)
                 ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                params![now],
            )?;
        }
        tx.commit()?;
        Ok(true)
    }
}
