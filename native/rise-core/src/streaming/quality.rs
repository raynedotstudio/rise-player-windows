//! Which version of a stream to play.

use url::Url;

const HEIGHTS: [i32; 5] = [720, 1080, 1440, 2160, 4320];

/// A screen this close above a step gains nothing visible from the next one, which costs about
/// twice the memory.
const UPSCALE_TOLERANCE: f64 = 1.1;

/// The yt-dlp format selector for a quality preset. Auto picks the best stream the screen can show.
pub fn format_selector(quality: &str, screen_width: i32, screen_height: i32) -> String {
    // Falls back to any stream when a site offers none within the limit or does not say how large
    // they are.
    let up_to = |height: i32| {
        format!("bestvideo[height<=?{height}]+bestaudio/best[height<=?{height}]/best")
    };
    match quality {
        "1080" => up_to(1080),
        "720" => up_to(720),
        "audio" => "bestaudio/best".to_owned(),
        _ => screen_height_limit(screen_width, screen_height).map_or_else(String::new, up_to),
    }
}

/// The most lines to play a video with for a quality preset, or for a number of lines. `None` is no limit.
pub fn line_limit(quality: &str, screen_width: i32, screen_height: i32) -> Option<i32> {
    match quality.parse() {
        Ok(lines) => Some(lines),
        Err(_) => screen_height_limit(screen_width, screen_height),
    }
}

/// The largest video height worth playing on a screen; `None` when the screen is unknown or larger
/// than any video.
pub fn screen_height_limit(screen_width: i32, screen_height: i32) -> Option<i32> {
    if screen_width <= 0 || screen_height <= 0 {
        return None;
    }
    // A 16:9 video is limited by the width of a tall screen, and by the height of a wide one.
    let needed =
        f64::from(screen_height).min(f64::from(screen_width) * 9.0 / 16.0) / UPSCALE_TOLERANCE;
    HEIGHTS
        .into_iter()
        .find(|height| f64::from(*height) >= needed)
}

struct Variant {
    url: Url,
    is_h264: bool,
    pixels: i64,
    bandwidth: i64,
}

impl Variant {
    fn is_better_than(&self, other: &Self, enough_pixels: i64) -> bool {
        if self.is_h264 != other.is_h264 {
            return self.is_h264;
        }
        if self.pixels == other.pixels {
            return self.bandwidth > other.bandwidth;
        }
        let is_enough = self.pixels >= enough_pixels;
        if is_enough != (other.pixels >= enough_pixels) {
            return is_enough;
        }
        if is_enough {
            self.pixels < other.pixels
        } else {
            self.pixels > other.pixels
        }
    }
}

/// The stream of an HLS master playlist to play as motion artwork shown `shown_size` pixels wide
/// and high: the smallest that is large enough, or the largest when none is. A decoder holds
/// several whole frames, so a larger stream only costs memory, battery and start-up time. H.264
/// comes before HEVC, which needs an optional codec on Windows.
pub fn pick_artwork_variant(playlist: &str, base: &str, shown_size: i64) -> Option<String> {
    let base = Url::parse(base).ok()?;
    let enough_pixels = shown_size.saturating_mul(shown_size);
    let mut best: Option<Variant> = None;
    let mut info: Option<&str> = None;
    for line in playlist.lines().map(str::trim) {
        if line.starts_with("#EXT-X-STREAM-INF") {
            info = Some(line);
            continue;
        }
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        let Some(info) = info.take() else {
            continue;
        };
        let (Some(bandwidth), Ok(url)) = (attribute(info, "BANDWIDTH="), base.join(line)) else {
            continue;
        };
        let number = |text: &str| -> i64 {
            let end = text
                .find(|c: char| !c.is_ascii_digit())
                .unwrap_or(text.len());
            text[..end].parse().unwrap_or(0)
        };
        let variant = Variant {
            url,
            is_h264: info.to_ascii_lowercase().contains("codecs=\"avc1"),
            pixels: attribute(info, "RESOLUTION=")
                .and_then(|size| size.split_once('x'))
                .map_or(0, |(width, height)| {
                    number(width).saturating_mul(number(height))
                }),
            bandwidth: number(bandwidth),
        };
        if best
            .as_ref()
            .map_or(true, |best| variant.is_better_than(best, enough_pixels))
        {
            best = Some(variant);
        }
    }
    best.map(|variant| variant.url.into())
}

/// The one file a stream's playlist cuts its segments from, or `None` when there are several. A
/// short loop is then simpler to play as that file.
pub fn single_file_of(playlist: &str, base: &str) -> Option<String> {
    let base = Url::parse(base).ok()?;
    let mut files = playlist
        .lines()
        .map(str::trim)
        .filter(|line| !line.is_empty() && !line.starts_with('#'))
        .map(|line| base.join(line).ok());
    let first = files.next()??;
    files
        .all(|file| file.as_ref() == Some(&first))
        .then(|| first.into())
}

/// What follows `name`, where it is a whole name: BANDWIDTH is not AVERAGE-BANDWIDTH.
fn attribute<'a>(info: &'a str, name: &str) -> Option<&'a str> {
    info.match_indices(name)
        .find(|(at, _)| !info[..*at].ends_with(|c: char| c.is_ascii_uppercase() || c == '-'))
        .map(|(at, _)| &info[at + name.len()..])
        .filter(|value| value.starts_with(|c: char| c.is_ascii_digit()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_stream_cut_from_one_file_is_that_file() {
        let base = "https://example.com/art/loop.m3u8";
        let one = "#EXTM3U\r\n#EXT-X-MAP:URI=\"a.mp4\",BYTERANGE=\"9@0\"\r\n#EXT-X-BYTERANGE:5@9\r\na.mp4\r\n#EXT-X-BYTERANGE:5@14\r\na.mp4\r\n";
        assert_eq!(
            single_file_of(one, base).as_deref(),
            Some("https://example.com/art/a.mp4")
        );
        assert_eq!(single_file_of("#EXTM3U\na.ts\nb.ts\n", base), None);
        assert_eq!(single_file_of("#EXTM3U\n", base), None);
    }
}
