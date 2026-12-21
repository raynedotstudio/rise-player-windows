use std::path::Path;

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PlaylistFormat {
    M3u = 0,
    M3u8 = 1,
    Pls = 2,
    Xspf = 3,
}

pub fn format_from_path(path: &str) -> Option<PlaylistFormat> {
    let ext = Path::new(path).extension()?.to_str()?.to_ascii_lowercase();
    match ext.as_str() {
        "m3u" => Some(PlaylistFormat::M3u),
        "m3u8" => Some(PlaylistFormat::M3u8),
        "pls" => Some(PlaylistFormat::Pls),
        "xspf" => Some(PlaylistFormat::Xspf),
        _ => None,
    }
}

pub fn parse_entries(format: PlaylistFormat, text: &str) -> Vec<String> {
    match format {
        PlaylistFormat::Pls => parse_pls(text),
        PlaylistFormat::Xspf => parse_xspf_locations(text),
        PlaylistFormat::M3u | PlaylistFormat::M3u8 => parse_m3u(text),
    }
}

fn parse_m3u(text: &str) -> Vec<String> {
    text.lines()
        .map(str::trim)
        .filter(|line| !line.is_empty() && !line.starts_with('#'))
        .map(str::to_owned)
        .collect()
}

fn parse_pls(text: &str) -> Vec<String> {
    text.lines()
        .map(str::trim)
        .filter_map(|line| {
            if line.len() >= 4 && line[..4].eq_ignore_ascii_case("file") {
                let (_, val) = line.split_once('=')?;
                let trimmed = val.trim();
                if !trimmed.is_empty() {
                    return Some(trimmed.to_owned());
                }
            }
            None
        })
        .collect()
}

fn parse_xspf_locations(text: &str) -> Vec<String> {
    let mut out = Vec::new();
    let mut rest = text;
    while let Some(start) = rest.find("<location") {
        let after_tag = &rest[start..];
        let Some(gt) = after_tag.find('>') else { break };
        let content_start = &after_tag[gt + 1..];
        let Some(end) = content_start.find("</location>") else { break };
        let raw = xml_unescape(content_start[..end].trim());
        if !raw.is_empty() {
            out.push(raw);
        }
        rest = &content_start[end + "</location>".len()..];
    }
    out
}

pub fn parse_xspf_annotation(text: &str) -> Option<String> {
    let start = text.find("<annotation")?;
    let after = &text[start..];
    let gt = after.find('>')?;
    let content = &after[gt + 1..];
    let end = content.find("</annotation>")?;
    let val = xml_unescape(content[..end].trim());
    if val.is_empty() { None } else { Some(val) }
}

pub fn render(format: PlaylistFormat, entries: &[&str], description: Option<&str>) -> String {
    match format {
        PlaylistFormat::Pls => render_pls(entries),
        PlaylistFormat::Xspf => render_xspf(entries, description),
        PlaylistFormat::M3u | PlaylistFormat::M3u8 => render_m3u(entries),
    }
}

fn render_m3u(entries: &[&str]) -> String {
    let mut out = String::from("#EXTM3U\n");
    for entry in entries {
        out.push_str(entry);
        out.push('\n');
    }
    out
}

fn render_pls(entries: &[&str]) -> String {
    use std::fmt::Write;
    let mut out = String::from("[playlist]\n");
    for (i, entry) in entries.iter().enumerate() {
        let number = i + 1;
        let title = Path::new(entry)
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or(entry);
        let _ = writeln!(&mut out, "File{number}={entry}\nTitle{number}={title}\nLength{number}=-1");
    }
    let _ = writeln!(&mut out, "NumberOfEntries={}\nVersion=2", entries.len());
    out
}

fn render_xspf(entries: &[&str], description: Option<&str>) -> String {
    let mut out = String::from("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<playlist version=\"1\" xmlns=\"http://xspf.org/ns/0/\">\n");
    if let Some(desc) = description.map(str::trim).filter(|s| !s.is_empty()) {
        out.push_str("  <annotation>");
        out.push_str(&xml_escape(desc));
        out.push_str("</annotation>\n");
    }
    out.push_str("  <trackList>\n");
    for entry in entries {
        let loc = to_xspf_location(entry);
        out.push_str("    <track><location>");
        out.push_str(&xml_escape(&loc));
        out.push_str("</location></track>\n");
    }
    out.push_str("  </trackList>\n</playlist>\n");
    out
}

fn to_xspf_location(entry: &str) -> String {
    if entry.contains("://") {
        entry.to_owned()
    } else {
        let normalized = entry.replace('\\', "/");
        if normalized.starts_with('/') {
            format!("file://{normalized}")
        } else {
            format!("file:///{normalized}")
        }
    }
}

fn xml_escape(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            _ => out.push(ch),
        }
    }
    out
}

fn xml_unescape(input: &str) -> String {
    input
        .replace("&amp;", "&")
        .replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&quot;", "\"")
        .replace("&apos;", "'")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn round_trips_m3u_pls_and_xspf() {
        let entries = ["C:\\Music\\track1.mp3", "https://example.com/stream.ogg"];
        let m3u = render(PlaylistFormat::M3u8, &entries, None);
        assert_eq!(parse_entries(PlaylistFormat::M3u8, &m3u), entries);

        let pls = render(PlaylistFormat::Pls, &entries, None);
        assert_eq!(parse_entries(PlaylistFormat::Pls, &pls), entries);

        let xspf = render(PlaylistFormat::Xspf, &entries, Some("Chill & Lo-Fi"));
        assert_eq!(parse_xspf_annotation(&xspf).as_deref(), Some("Chill & Lo-Fi"));
        assert_eq!(parse_entries(PlaylistFormat::Xspf, &xspf).len(), 2);
    }
}
