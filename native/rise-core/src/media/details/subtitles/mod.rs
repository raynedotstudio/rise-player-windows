//! The subtitles inside a video: which there are, putting in more from files, and taking them out.
//! The pictures and the sound are copied as they are. Only Matroska, `WebM`, MP4 and `QuickTime`
//! files can be changed; the others hold no subtitles that programs agree on.

mod matroska;
mod movie;
mod text;

use std::fs::{self, File};
use std::io::{self, Read, Seek};
use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};

use super::open;
use crate::error::{CoreError, CoreResult};
use text::Sheet;

/// The languages to choose from: the short code, and the longer ones that Matroska and MP4 files
/// have, which differ for some.
const LANGUAGES: [(&str, &str, &str); 48] = [
    ("ar", "ara", "ara"),
    ("bg", "bul", "bul"),
    ("bn", "ben", "ben"),
    ("ca", "cat", "cat"),
    ("cs", "cze", "ces"),
    ("cy", "wel", "cym"),
    ("da", "dan", "dan"),
    ("de", "ger", "deu"),
    ("el", "gre", "ell"),
    ("en", "eng", "eng"),
    ("es", "spa", "spa"),
    ("et", "est", "est"),
    ("eu", "baq", "eus"),
    ("fa", "per", "fas"),
    ("fi", "fin", "fin"),
    ("fr", "fre", "fra"),
    ("ga", "gle", "gle"),
    ("gl", "glg", "glg"),
    ("he", "heb", "heb"),
    ("hi", "hin", "hin"),
    ("hr", "hrv", "hrv"),
    ("hu", "hun", "hun"),
    ("id", "ind", "ind"),
    ("is", "ice", "isl"),
    ("it", "ita", "ita"),
    ("ja", "jpn", "jpn"),
    ("ko", "kor", "kor"),
    ("lt", "lit", "lit"),
    ("lv", "lav", "lav"),
    ("ms", "may", "msa"),
    ("nb", "nob", "nob"),
    ("nl", "dut", "nld"),
    ("no", "nor", "nor"),
    ("pl", "pol", "pol"),
    ("pt", "por", "por"),
    ("ro", "rum", "ron"),
    ("ru", "rus", "rus"),
    ("sk", "slo", "slk"),
    ("sl", "slv", "slv"),
    ("sr", "srp", "srp"),
    ("sv", "swe", "swe"),
    ("ta", "tam", "tam"),
    ("te", "tel", "tel"),
    ("th", "tha", "tha"),
    ("tr", "tur", "tur"),
    ("uk", "ukr", "ukr"),
    ("vi", "vie", "vie"),
    ("zh", "chi", "zho"),
];

/// The short codes to choose from.
pub fn languages() -> Vec<&'static str> {
    LANGUAGES.iter().map(|(short, ..)| *short).collect()
}

/// The short code for any of a language, or what was given when it is not one of these.
fn short_code(code: &str) -> String {
    let main = code.split(['-', '_']).next().unwrap_or_default();
    let known = LANGUAGES.iter().find(|(a, b, c)| {
        [a, b, c]
            .iter()
            .any(|known| known.eq_ignore_ascii_case(main))
    });
    match known {
        _ if matches!(main, "" | "und" | "mis" | "zxx") => String::new(),
        Some((short, ..)) if main.len() == code.len() => (*short).to_owned(),
        _ => code.to_owned(),
    }
}

/// The codes for Matroska and for MP4.
fn long_codes(code: &str) -> (&'static str, &'static str) {
    let main = code.split('-').next().unwrap_or_default();
    let known = LANGUAGES.iter().find(|(short, ..)| *short == main);
    known.map_or(("und", "und"), |(_, matroska, movie)| (matroska, movie))
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Track {
    /// What tells it apart in its file.
    pub id: u64,
    /// Blank when it is not known.
    pub language: String,
    pub title: String,
    /// `SubRip`.
    pub format: String,
    pub is_forced: bool,
    /// Says the sounds too.
    pub is_for_deaf: bool,
}

#[derive(Debug, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Embedded {
    /// Whether subtitles can be put in and taken out.
    pub can_edit: bool,
    pub tracks: Vec<Track>,
}

/// What is in a file of subtitles.
#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Checked {
    /// How many lines it has.
    pub count: usize,
    /// As its name says it, or blank.
    pub language: String,
    pub is_forced: bool,
}

/// Subtitles to put in.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct New {
    pub path: PathBuf,
    /// A short code, or blank.
    pub language: String,
    pub title: String,
    pub is_forced: bool,
}

struct Added {
    about: New,
    sheet: Sheet,
}

enum Kind {
    Matroska,
    Movie,
}

fn kind_of(file: &mut File) -> io::Result<Option<Kind>> {
    let mut start = Vec::new();
    file.rewind()?;
    (&mut *file).take(12).read_to_end(&mut start)?;
    Ok(if start.starts_with(&super::matroska::START) {
        Some(Kind::Matroska)
    } else if matches!(start.get(4..8), Some(b"ftyp" | b"moov" | b"wide")) {
        Some(Kind::Movie)
    } else {
        None
    })
}

/// The subtitles in a video.
///
/// # Errors
/// It cannot be opened.
pub fn list(path: &Path) -> CoreResult<Embedded> {
    let mut file = open(path, false)?;
    let found = match kind_of(&mut file).map_err(|e| CoreError::io(path, e))? {
        Some(Kind::Matroska) => matroska::list(&mut file),
        Some(Kind::Movie) => movie::list(&mut file),
        None => Ok(Embedded::default()),
    };
    // A damaged one is still shown, and only cannot be changed.
    Ok(found.unwrap_or_default())
}

fn read_sheet(path: &Path) -> CoreResult<Sheet> {
    let bytes = fs::read(path).map_err(|e| CoreError::io(path, e))?;
    let sheet = Sheet::parse(&text::decode(&bytes));
    sheet.ok_or_else(|| CoreError::Unsupported(format!("{} has no subtitles", path.display())))
}

/// Looks into a file of subtitles before it is put in.
///
/// # Errors
/// [`CoreError::Unsupported`] when there are none in it.
pub fn check(path: &Path) -> CoreResult<Checked> {
    let count = read_sheet(path)?.lines.len();
    // `Film.en.forced.srt`
    let name = path.file_stem().unwrap_or_default().to_string_lossy();
    let mut language = String::new();
    let mut is_forced = false;
    for part in name.split('.').skip(1) {
        is_forced |= part.eq_ignore_ascii_case("forced");
        let short = short_code(&part.to_ascii_lowercase());
        let main = short.split(['-', '_']).next().unwrap_or_default();
        if LANGUAGES.iter().any(|(code, ..)| *code == main) {
            main.clone_into(&mut language);
        }
    }
    Ok(Checked {
        count,
        language,
        is_forced,
    })
}

/// Takes out the tracks with these ids, and puts in others. The video is as it was when it fails.
///
/// # Errors
/// [`CoreError::Unsupported`] when the video cannot hold subtitles, or a file has none.
pub fn edit(path: &Path, remove: &[u64], add: &[New]) -> CoreResult<()> {
    if remove.is_empty() && add.is_empty() {
        return Ok(());
    }
    let read = |about: &New| {
        Ok(Added {
            sheet: read_sheet(&about.path)?,
            about: about.clone(),
        })
    };
    let added = add.iter().map(read).collect::<CoreResult<Vec<_>>>()?;
    let failed = |e: io::Error| match e.kind() {
        io::ErrorKind::InvalidData | io::ErrorKind::Unsupported => {
            CoreError::Unsupported(format!("{}: {e}", path.display()))
        }
        _ => CoreError::io(path, e),
    };
    // For writing, so that one that is protected or in use is refused before the work.
    let mut file = open(path, true)?;
    match kind_of(&mut file).map_err(failed)? {
        Some(Kind::Movie) => movie::edit(&mut file, remove, &added).map_err(failed),
        Some(Kind::Matroska) => {
            let mut aside = path.as_os_str().to_owned();
            aside.push(".part");
            let aside = PathBuf::from(aside);
            let written = matroska::edit(&mut file, &aside, remove, &added)
                .and_then(|()| keep_creation(&file, &aside));
            drop(file);
            let written = written.and_then(|()| fs::rename(&aside, path));
            if written.is_err() {
                let _ = fs::remove_file(&aside);
            }
            written.map_err(failed)
        }
        None => Err(CoreError::Unsupported(format!(
            "{}: it cannot hold subtitles",
            path.display()
        ))),
    }
}

/// The new file is the same video to the user.
#[cfg(windows)]
fn keep_creation(file: &File, aside: &Path) -> io::Result<()> {
    use std::os::windows::fs::FileTimesExt;
    let times = fs::FileTimes::new().set_created(file.metadata()?.created()?);
    File::options().write(true).open(aside)?.set_times(times)
}

#[cfg(not(windows))]
fn keep_creation(file: &File, aside: &Path) -> io::Result<()> {
    fs::set_permissions(aside, file.metadata()?.permissions())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_language_has_one_short_code() {
        assert_eq!(short_code("fre"), "fr");
        assert_eq!(short_code("fra"), "fr");
        assert_eq!(short_code("und"), "");
        assert_eq!(short_code("pt-BR"), "pt-BR");
        assert_eq!(short_code("tlh"), "tlh");
        assert_eq!(long_codes("de"), ("ger", "deu"));
        assert_eq!(long_codes("pt-BR"), ("por", "por"));
        assert_eq!(long_codes(""), ("und", "und"));
    }
}
