//! Turns a Microsoft Smooth Streaming manifest into the MPEG-DASH one that says the same, which mpv
//! can play.

use std::fmt::Write as _;

use quick_xml::escape::escape;
use quick_xml::events::{BytesStart, Event};
use quick_xml::Reader;

use crate::error::{CoreError, CoreResult};
use crate::text::contains_ignoring_case;

const HEAD: &str = r#"<?xml version="1.0" encoding="utf-8"?>
<MPD xmlns="urn:mpeg:dash:schema:mpd:2011""#;

pub fn is_manifest(xml: &str) -> bool {
    contains_ignoring_case(xml, "<SmoothStreamingMedia")
}

pub fn is_protected(xml: &str) -> bool {
    contains_ignoring_case(xml, "<Protection") || contains_ignoring_case(xml, "<ContentProtection")
}

struct Attributes(Vec<(String, String)>);

impl Attributes {
    fn of(tag: &BytesStart<'_>) -> CoreResult<Self> {
        tag.attributes()
            .map(|attribute| {
                let attribute = attribute.map_err(|e| unreadable(&e))?;
                let name =
                    String::from_utf8_lossy(attribute.key.local_name().as_ref()).into_owned();
                let value = attribute.unescape_value().map_err(|e| unreadable(&e))?;
                Ok((name, value.into_owned()))
            })
            .collect::<CoreResult<_>>()
            .map(Self)
    }

    fn text(&self, name: &str) -> Option<&str> {
        self.0
            .iter()
            .find(|(own, _)| own == name)
            .map(|(_, value)| value.as_str())
    }

    fn number(&self, name: &str) -> Option<i64> {
        self.text(name)?.trim().parse().ok()
    }
}

fn unreadable(error: &impl ToString) -> CoreError {
    CoreError::parse("Smooth Streaming manifest", error)
}

/// A video or audio stream while its parts are read.
struct Stream {
    kind: &'static str,
    head: String,
    times: String,
    versions: String,
    next_time: i64,
    version_count: usize,
}

impl Stream {
    fn new(tag: &Attributes, id: usize, scale: i64) -> Option<Self> {
        let kind = match tag.text("Type")?.to_ascii_lowercase().as_str() {
            "video" => "video",
            "audio" => "audio",
            _ => return None,
        };
        let address = tag.text("Url").filter(|url| !url.trim().is_empty())?;
        let scale = tag.number("TimeScale").unwrap_or(scale);
        let mut head = format!(r#"    <AdaptationSet id="{id}" contentType="{kind}""#);
        if let Some(language) = tag.text("Language").filter(|text| !text.trim().is_empty()) {
            let _ = write!(head, r#" lang="{}""#, escape(language));
        }
        let _ = write!(
            head,
            ">\n      <SegmentTemplate timescale=\"{scale}\" media=\"{}\">\n        <SegmentTimeline>\n",
            escape(dash_address(address))
        );
        Some(Self {
            kind,
            head,
            times: String::new(),
            versions: String::new(),
            next_time: 0,
            version_count: 0,
        })
    }

    fn add_chunk(&mut self, tag: &Attributes) {
        if let Some(time) = tag.number("t") {
            self.next_time = time;
        }
        let length = tag.number("d").unwrap_or(0);
        if length <= 0 {
            return;
        }
        let count = tag.number("r").unwrap_or(1).max(1);
        let _ = write!(
            self.times,
            r#"          <S t="{}" d="{length}""#,
            self.next_time
        );
        if count > 1 {
            let _ = write!(self.times, r#" r="{}""#, count - 1);
        }
        self.times.push_str(" />\n");
        self.next_time = self.next_time.saturating_add(length.saturating_mul(count));
    }

    fn add_version(&mut self, tag: &Attributes) {
        let Some(bitrate) = tag.number("Bitrate").filter(|rate| *rate > 0) else {
            return;
        };
        let _ = write!(
            self.versions,
            r#"      <Representation id="{}_{}" bandwidth="{bitrate}""#,
            self.kind, self.version_count
        );
        self.version_count += 1;
        for (name, most, own) in [
            ("width", "MaxWidth", "Width"),
            ("height", "MaxHeight", "Height"),
        ] {
            let size = tag.number(most).or_else(|| tag.number(own)).unwrap_or(0);
            if size > 0 {
                let _ = write!(self.versions, r#" {name}="{size}""#);
            }
        }
        let codec = codec_of(tag.text("FourCC").unwrap_or(""), self.kind);
        let _ = write!(self.versions, r#" codecs="{codec}""#);
        if let Some(rate) = tag.text("SamplingRate").filter(|rate| !rate.is_empty()) {
            let _ = write!(self.versions, r#" audioSamplingRate="{}""#, escape(rate));
        }
        self.versions.push_str(" />\n");
    }

    fn write_to(&self, out: &mut String) {
        out.push_str(&self.head);
        out.push_str(&self.times);
        out.push_str("        </SegmentTimeline>\n      </SegmentTemplate>\n");
        out.push_str(&self.versions);
        out.push_str("    </AdaptationSet>\n");
    }
}

fn codec_of(four_cc: &str, kind: &str) -> &'static str {
    match four_cc.to_ascii_uppercase().as_str() {
        "HEVC" | "HVC1" => "hvc1.1.6.L93.B0",
        "EC-3" => "ec-3",
        "H264" | "AVC1" => "avc1.4d401f",
        "AACL" | "AACP" => "mp4a.40.2",
        _ if kind == "video" => "avc1.4d401f",
        _ => "mp4a.40.2",
    }
}

/// The address of a part, with DASH's names for what changes: `{bitrate}` and `{start time}`.
fn dash_address(address: &str) -> String {
    let mut out = String::with_capacity(address.len());
    let mut rest = address;
    while let Some(start) = rest.find('{') {
        out.push_str(&rest[..start]);
        rest = &rest[start..];
        let end = rest.find('}').map_or(rest.len(), |end| end + 1);
        let name: String = rest[..end]
            .chars()
            .filter(|c| !c.is_whitespace())
            .collect::<String>()
            .to_ascii_lowercase();
        out.push_str(match name.as_str() {
            "{bitrate}" => "$Bandwidth$",
            "{starttime}" => "$Time$",
            _ => &rest[..end],
        });
        rest = &rest[end..];
    }
    out.push_str(rest);
    out
}

/// The folder a manifest is in, which its parts' addresses start from.
fn folder_of(address: &str) -> String {
    let path = address.split('?').next().unwrap_or(address);
    match path.rfind('/') {
        Some(slash) => path[..=slash].to_owned(),
        None => format!("{path}/"),
    }
}

/// The DASH manifest for a Smooth Streaming one that was read from `address`.
pub fn to_dash(xml: &str, address: &str) -> CoreResult<String> {
    let mut reader = Reader::from_str(xml.trim_start_matches('\u{feff}'));
    let mut out = String::new();
    let mut scale = 10_000_000;
    let mut id = 0;
    let mut stream: Option<Stream> = None;
    loop {
        let event = reader.read_event().map_err(|e| unreadable(&e))?;
        let (tag, is_empty) = match &event {
            Event::Start(tag) => (tag, false),
            Event::Empty(tag) => (tag, true),
            Event::End(tag) => {
                if tag.local_name().as_ref() == b"StreamIndex" {
                    if let Some(stream) = stream.take() {
                        stream.write_to(&mut out);
                    }
                }
                continue;
            }
            Event::Eof => break,
            _ => continue,
        };
        let is_first = out.is_empty();
        let attributes = Attributes::of(tag)?;
        match tag.local_name().as_ref() {
            _ if is_first => {
                scale = attributes.number("TimeScale").unwrap_or(scale);
                out.push_str(HEAD);
                write_presentation(&mut out, &attributes, scale);
                let base = folder_of(address);
                let _ = write!(
                    out,
                    " minBufferTime=\"PT2S\" profiles=\"urn:mpeg:dash:profile:isoff-live:2011\">\n  \
                     <Period>\n    <BaseURL>{}</BaseURL>\n",
                    escape(&base)
                );
            }
            b"StreamIndex" => {
                stream = Stream::new(&attributes, id, scale);
                id += usize::from(stream.is_some());
                if is_empty {
                    if let Some(stream) = stream.take() {
                        stream.write_to(&mut out);
                    }
                }
            }
            b"c" => {
                if let Some(stream) = &mut stream {
                    stream.add_chunk(&attributes);
                }
            }
            b"QualityLevel" => {
                if let Some(stream) = &mut stream {
                    stream.add_version(&attributes);
                }
            }
            _ => {}
        }
    }
    if out.is_empty() {
        return Err(unreadable(&"it is empty"));
    }
    out.push_str("  </Period>\n</MPD>\n");
    Ok(out)
}

fn write_presentation(out: &mut String, root: &Attributes, scale: i64) {
    let is_live = root
        .text("IsLive")
        .is_some_and(|live| live.eq_ignore_ascii_case("true"));
    let length = root.number("Duration").unwrap_or(0);
    let _ = write!(
        out,
        r#" type="{}""#,
        if is_live { "dynamic" } else { "static" }
    );
    if !is_live && length > 0 && scale > 0 {
        // Whole milliseconds are as close as anything reads it.
        let seconds = (length as f64 / scale as f64 * 1000.0).round() / 1000.0;
        let _ = write!(out, r#" mediaPresentationDuration="PT{seconds}S""#);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const MANIFEST: &str = r#"<?xml version="1.0"?>
<SmoothStreamingMedia MajorVersion="2" Duration="1205000000">
  <StreamIndex Type="video" Url="Q({bitrate})/F(video={start time})" TimeScale="1000">
    <QualityLevel Bitrate="0" />
    <QualityLevel Bitrate="900000" FourCC="H264" MaxWidth="1280" MaxHeight="720" />
    <QualityLevel Bitrate="400000" FourCC="HVC1" Width="640" Height="360" />
    <c t="500" d="2000" r="3" /><c d="1000" /><c d="0" />
  </StreamIndex>
  <StreamIndex Type="text" Url="x" />
  <StreamIndex Type="audio" Language="en" Url="A({Bitrate})&amp;t={start  time}">
    <QualityLevel Bitrate="128000" FourCC="AACL" SamplingRate="44100" />
    <c d="20000000" />
  </StreamIndex>
</SmoothStreamingMedia>"#;

    #[test]
    fn a_manifest_becomes_the_dash_one_that_says_the_same() {
        let dash = to_dash(MANIFEST, "https://cdn.example/a.ism/Manifest?b=/c").expect("dash");
        for part in [
            r#"type="static" mediaPresentationDuration="PT120.5S""#,
            "<BaseURL>https://cdn.example/a.ism/</BaseURL>",
            r#"<AdaptationSet id="0" contentType="video">"#,
            r#"timescale="1000" media="Q($Bandwidth$)/F(video=$Time$)""#,
            r#"<S t="500" d="2000" r="2" />"#,
            r#"<S t="6500" d="1000" />"#,
            r#"<Representation id="video_0" bandwidth="900000" width="1280" height="720" codecs="avc1.4d401f" />"#,
            r#"<Representation id="video_1" bandwidth="400000" width="640" height="360" codecs="hvc1.1.6.L93.B0" />"#,
            r#"<AdaptationSet id="1" contentType="audio" lang="en">"#,
            r#"timescale="10000000" media="A($Bandwidth$)&amp;t=$Time$""#,
            r#"codecs="mp4a.40.2" audioSamplingRate="44100" />"#,
        ] {
            assert!(dash.contains(part), "{part} is missing from {dash}");
        }
        assert!(!dash.contains(r#" d="0""#) && !dash.contains(r#"contentType="text""#));
        assert!(dash.ends_with("  </Period>\n</MPD>\n"));
    }

    #[test]
    fn manifests_are_told_apart() {
        assert!(is_manifest(MANIFEST) && !is_protected(MANIFEST));
        assert!(is_protected("<smoothstreamingmedia><protection>"));
        assert!(to_dash("", "https://x/").is_err());
        assert!(to_dash("<a><b></a>", "https://x/").is_err());
    }
}
