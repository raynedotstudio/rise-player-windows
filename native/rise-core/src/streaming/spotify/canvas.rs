//! Spotify's Canvas service (`canvaz-cache`): the short looping videos shown behind tracks. It
//! speaks protocol buffers; only the fields the app reads are handled.

use serde::Serialize;
use url::Url;

const VARINT: u8 = 0;
const FIXED64: u8 = 1;
const LENGTH_DELIMITED: u8 = 2;
const FIXED32: u8 = 5;

/// Canvas types that are video: 1 video, 2 looping, 3 looping from a random point (0 is an image
/// and 4 a GIF).
const VIDEO_TYPES: std::ops::RangeInclusive<u64> = 1..=3;

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CanvasVideo {
    pub track_uri: String,
    pub url: String,
}

/// A request for the canvases of these tracks (`spotify:track:{id}`).
pub fn encode_request(track_uris: &[String]) -> Vec<u8> {
    let mut request = Vec::new();
    for uri in track_uris {
        let mut entity = Vec::new();
        write_bytes(&mut entity, 1, uri.as_bytes());
        write_bytes(&mut request, 1, &entity);
    }
    request
}

/// The video canvases in a response, in order. A damaged response keeps whatever came before the
/// damage.
pub fn parse_response(response: &[u8]) -> Vec<CanvasVideo> {
    let mut videos = Vec::new();
    let mut reader = Reader(response);
    while let Some((field, wire)) = reader.tag() {
        if field == 1 && wire == LENGTH_DELIMITED {
            match reader.bytes().and_then(parse_canvas) {
                Some(canvas) => videos.extend(canvas),
                None => break,
            }
        } else if reader.skip(wire).is_none() {
            break;
        }
    }
    videos
}

/// `None` when damaged; `Some(None)` when it is not a video.
fn parse_canvas(canvas: &[u8]) -> Option<Option<CanvasVideo>> {
    let text = |bytes: &[u8]| String::from_utf8_lossy(bytes).into_owned();
    let (mut url, mut track_uri, mut canvas_type) = (String::new(), String::new(), 0);
    let mut reader = Reader(canvas);
    while !reader.0.is_empty() {
        let tag = reader.varint()?;
        match (tag >> 3, (tag & 7) as u8) {
            (0, _) => break,
            (2, LENGTH_DELIMITED) => url = text(reader.bytes()?),
            (4, VARINT) => canvas_type = reader.varint()?,
            (5, LENGTH_DELIMITED) => track_uri = text(reader.bytes()?),
            (_, wire) => reader.skip(wire)?,
        }
    }
    let is_video = VIDEO_TYPES.contains(&canvas_type)
        && !track_uri.is_empty()
        && Url::parse(&url).is_ok_and(|url| url.scheme() == "https");
    Some(is_video.then_some(CanvasVideo { track_uri, url }))
}

fn write_bytes(out: &mut Vec<u8>, field: u8, value: &[u8]) {
    out.push(field << 3 | LENGTH_DELIMITED);
    let mut length = value.len();
    while length >= 0x80 {
        out.push(length as u8 | 0x80);
        length >>= 7;
    }
    out.push(length as u8);
    out.extend_from_slice(value);
}

/// What is left of a message. Every read gives `None` when the message is damaged.
struct Reader<'a>(&'a [u8]);

impl<'a> Reader<'a> {
    fn tag(&mut self) -> Option<(u64, u8)> {
        if self.0.is_empty() {
            return None;
        }
        let tag = self.varint()?;
        (tag >> 3 > 0).then_some((tag >> 3, (tag & 7) as u8))
    }

    fn varint(&mut self) -> Option<u64> {
        let mut value = 0u64;
        for shift in (0..64).step_by(7) {
            let (&byte, rest) = self.0.split_first()?;
            self.0 = rest;
            value |= u64::from(byte & 0x7F) << shift;
            if byte < 0x80 {
                return Some(value);
            }
        }
        None
    }

    fn bytes(&mut self) -> Option<&'a [u8]> {
        let length = usize::try_from(self.varint()?).ok()?;
        self.advance(length)
    }

    fn advance(&mut self, length: usize) -> Option<&'a [u8]> {
        let (bytes, rest) = self.0.split_at_checked(length)?;
        self.0 = rest;
        Some(bytes)
    }

    fn skip(&mut self, wire: u8) -> Option<()> {
        match wire {
            VARINT => self.varint().map(drop),
            FIXED64 => self.advance(8).map(drop),
            LENGTH_DELIMITED => self.bytes().map(drop),
            FIXED32 => self.advance(4).map(drop),
            _ => None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn damage_never_panics() {
        let message = encode_request(&["spotify:track:x".repeat(20)]);
        for end in 0..message.len() {
            assert!(parse_response(&message[..end]).is_empty());
        }
        assert!(parse_response(&[0xFF; 40]).is_empty());
        assert!(
            parse_response(&[0x0A, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F])
                .is_empty()
        );
    }
}
