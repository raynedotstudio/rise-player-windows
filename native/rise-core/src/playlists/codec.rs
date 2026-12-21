//! Text-level encoding and decoding of playlist files. No file system access: [`super`] resolves
//! the raw entries returned here against the playlist's location.

use quick_xml::escape::escape;
use quick_xml::events::Event;
use quick_xml::Reader;

use super::PlaylistFormat;
use crate::error::{CoreError, CoreResult};

/// The raw contents of a playlist file before entries are resolved.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct DecodedPlaylist {
    /// Entries exactly as written: paths (possibly relative), `file://` URIs or stream URLs.
    pub entries: Vec<String>,
    /// The XSPF `<annotation>`; other formats have no description field.
    pub description: Option<String>,
}

pub fn decode(format: PlaylistFormat, text: &str) -> CoreResult<DecodedPlaylist> {
    let text = text.strip_prefix('\u{FEFF}').unwrap_or(text);
    match format {
        PlaylistFormat::M3u | PlaylistFormat::M3u8 => Ok(DecodedPlaylist {
            entries: decode_m3u(text),
            description: None,
        }),
        PlaylistFormat::Pls => Ok(DecodedPlaylist {
            entries: decode_pls(text),
            description: None,
        }),
        PlaylistFormat::Xspf => decode_xspf(text),
    }
}

pub fn encode(format: PlaylistFormat, entries: &[String], description: Option<&str>) -> String {
    match format {
        PlaylistFormat::M3u | PlaylistFormat::M3u8 => encode_m3u(entries),
        PlaylistFormat::Pls => encode_pls(entries),
        PlaylistFormat::Xspf => encode_xspf(entries, description),
    }
}

fn decode_m3u(text: &str) -> Vec<String> {
    text.lines()
        .map(str::trim)
        .filter(|line| !line.is_empty() && !line.starts_with('#'))
        .map(str::to_owned)
        .collect()
}

fn decode_pls(text: &str) -> Vec<String> {
    text.lines()
        .filter_map(|line| line.trim().split_once('='))
        .filter(|(key, _)| {
            key.get(..4)
                .is_some_and(|prefix| prefix.eq_ignore_ascii_case("file"))
        })
        .map(|(_, value)| value.trim())
        .filter(|value| !value.is_empty())
        .map(str::to_owned)
        .collect()
}

/// Reads `<location>` elements and the playlist-level `<annotation>`, ignoring namespaces so
/// files from tools that omit or alias the XSPF namespace still load.
fn decode_xspf(text: &str) -> CoreResult<DecodedPlaylist> {
    #[derive(PartialEq)]
    enum Capture {
        None,
        Location,
        Annotation,
    }

    let mut reader = Reader::from_str(text);
    let mut playlist = DecodedPlaylist::default();
    let mut depth = 0usize;
    let mut capture = Capture::None;
    let mut buffer = String::new();

    loop {
        match reader
            .read_event()
            .map_err(|e| CoreError::parse("XSPF playlist", &e))?
        {
            Event::Start(start) => {
                depth += 1;
                capture = match start.local_name().as_ref() {
                    b"location" => Capture::Location,
                    // Only the playlist's own annotation (depth 2), not a track's.
                    b"annotation" if depth == 2 => Capture::Annotation,
                    _ => Capture::None,
                };
                buffer.clear();
            }
            Event::Text(text) if capture != Capture::None => {
                buffer.push_str(
                    &text
                        .unescape()
                        .map_err(|e| CoreError::parse("XSPF playlist", &e))?,
                );
            }
            Event::CData(data) if capture != Capture::None => {
                buffer.push_str(&String::from_utf8_lossy(&data));
            }
            Event::End(_) => {
                let value = buffer.trim();
                match capture {
                    Capture::Location if !value.is_empty() => {
                        playlist.entries.push(value.to_owned());
                    }
                    Capture::Annotation if !value.is_empty() => {
                        playlist.description = Some(value.to_owned());
                    }
                    _ => {}
                }
                capture = Capture::None;
                depth = depth.saturating_sub(1);
            }
            Event::Eof => break,
            _ => {}
        }
    }
    Ok(playlist)
}

fn encode_m3u(entries: &[String]) -> String {
    let mut out = String::from("#EXTM3U\n");
    for entry in entries {
        out.push_str(entry);
        out.push('\n');
    }
    out
}

fn encode_pls(entries: &[String]) -> String {
    use std::fmt::Write;
    let mut out = String::from("[playlist]\n");
    for (i, entry) in entries.iter().enumerate() {
        let n = i + 1;
        let title = file_stem(entry);
        // Writing to a String cannot fail.
        let _ = write!(out, "File{n}={entry}\nTitle{n}={title}\nLength{n}=-1\n");
    }
    let _ = write!(out, "NumberOfEntries={}\nVersion=2\n", entries.len());
    out
}

fn encode_xspf(entries: &[String], description: Option<&str>) -> String {
    let mut out = String::from(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<playlist version=\"1\" xmlns=\"http://xspf.org/ns/0/\">\n",
    );
    if let Some(description) = description.map(str::trim).filter(|d| !d.is_empty()) {
        out.push_str("  <annotation>");
        out.push_str(&escape(description));
        out.push_str("</annotation>\n");
    }
    out.push_str("  <trackList>\n");
    for entry in entries {
        out.push_str("    <track>\n      <location>");
        out.push_str(&escape(super::location::to_uri(entry)));
        out.push_str("</location>\n    </track>\n");
    }
    out.push_str("  </trackList>\n</playlist>\n");
    out
}

/// The file name without extension, for PLS `Title` lines (URLs keep their last path segment).
fn file_stem(entry: &str) -> &str {
    let name = entry
        .trim_end_matches(['/', '\\'])
        .rsplit(['/', '\\'])
        .next()
        .unwrap_or(entry);
    match name.rfind('.') {
        Some(dot) if dot > 0 => &name[..dot],
        _ => name,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn strings(items: &[&str]) -> Vec<String> {
        items.iter().map(|s| (*s).to_owned()).collect()
    }

    #[test]
    fn m3u_skips_comments_blank_lines_and_bom() {
        let decoded = decode(
            PlaylistFormat::M3u8,
            "\u{FEFF}#EXTM3U\r\n#EXTINF:1,x\r\n\r\n a.mp3 \r\nb.flac",
        )
        .expect("m3u");
        assert_eq!(decoded.entries, strings(&["a.mp3", "b.flac"]));
    }

    #[test]
    fn pls_reads_file_keys_case_insensitively_and_survives_non_ascii() {
        let text =
            "[playlist]\nFILE1=one.mp3\nTitle1=One\nfile2 = two.mp3\nééé=nope\nNumberOfEntries=2";
        assert_eq!(
            decode(PlaylistFormat::Pls, text).expect("pls").entries,
            strings(&["one.mp3", "two.mp3"])
        );
    }

    #[test]
    fn round_trips_every_format() {
        let entries = strings(&["https://example.com/stream.ogg", "relative/track.mp3"]);
        for format in [
            PlaylistFormat::M3u,
            PlaylistFormat::M3u8,
            PlaylistFormat::Pls,
        ] {
            let decoded = decode(format, &encode(format, &entries, None)).expect("decode");
            assert_eq!(decoded.entries, entries, "{format:?}");
        }
    }

    #[test]
    fn xspf_escapes_once_and_reads_only_the_playlist_annotation() {
        let entries = strings(&["https://example.com/a?x=1&y=2"]);
        let text = encode(
            PlaylistFormat::Xspf,
            &entries,
            Some("Chill & <Lo-Fi> &amp; more"),
        );
        let decoded = decode(PlaylistFormat::Xspf, &text).expect("xspf");
        assert_eq!(decoded.entries, entries);
        assert_eq!(
            decoded.description.as_deref(),
            Some("Chill & <Lo-Fi> &amp; more")
        );

        let nested = r#"<playlist><trackList><track><location>a.mp3</location><annotation>track note</annotation></track></trackList></playlist>"#;
        let decoded = decode(PlaylistFormat::Xspf, nested).expect("xspf");
        assert_eq!(decoded.description, None);
    }

    #[test]
    fn xspf_reports_malformed_xml() {
        assert!(matches!(
            decode(PlaylistFormat::Xspf, "<playlist><trackList></playlist>"),
            Err(CoreError::Parse { .. })
        ));
    }

    #[test]
    fn pls_titles_come_from_the_file_stem() {
        assert_eq!(file_stem(r"C:\Music\Song.Name.flac"), "Song.Name");
        assert_eq!(file_stem("https://host/live"), "live");
    }
}
