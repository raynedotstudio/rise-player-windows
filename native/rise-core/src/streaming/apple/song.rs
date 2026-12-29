//! Apple's protected songs as its servers send them: what the player is told of a song, the list of
//! its pieces, and the pieces themselves. The sound stays encrypted here; the system's own licensed
//! player decrypts it.

use serde::Deserialize;
use url::Url;

use crate::text::{decode_base64, encode_base64};

/// Songs at 256 kbit/s, encrypted the way Windows' player can take them.
const FLAVOR: &str = "28:ctrp256";
const PLAYREADY: [u8; 16] = [
    0x9A, 0x04, 0xF0, 0x79, 0x98, 0x40, 0x42, 0x86, 0xAB, 0x92, 0xE6, 0x5B, 0xE0, 0x88, 0x5F, 0x95,
];
const TICKS_PER_SECOND: u64 = 10_000_000;

/// What the service says of a song that is about to be played.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Offer {
    pub playlist: String,
    pub license: String,
    pub title: String,
    pub artist: String,
    pub album: String,
    /// In milliseconds.
    pub duration: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Playback {
    #[serde(default)]
    song_list: Vec<Song>,
    #[serde(default)]
    failure_type: Option<serde_json::Value>,
}

#[derive(Deserialize)]
struct Song {
    #[serde(default)]
    assets: Vec<Asset>,
    #[serde(default, rename = "hls-key-server-url")]
    license: String,
}

#[derive(Deserialize)]
struct Asset {
    #[serde(default)]
    flavor: String,
    #[serde(default, rename = "URL")]
    url: String,
    #[serde(default)]
    metadata: Metadata,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
struct Metadata {
    item_name: String,
    artist_name: String,
    playlist_name: String,
    duration: i64,
}

/// The song in the service's answer, or why there is none.
pub fn parse_offer(json: &[u8]) -> Result<Offer, String> {
    let playback: Playback = serde_json::from_slice(json).map_err(|e| e.to_string())?;
    let Some(song) = playback.song_list.into_iter().next() else {
        let why = playback.failure_type.map(|v| v.to_string());
        return Err(format!("no song: {}", why.as_deref().unwrap_or("unknown")));
    };
    let asset = song.assets.into_iter().find(|a| a.flavor == FLAVOR);
    let asset = asset.filter(|a| !a.url.is_empty() && !song.license.is_empty());
    let asset = asset.ok_or("not in a form Windows plays")?;
    Ok(Offer {
        playlist: asset.url,
        license: song.license,
        title: asset.metadata.item_name,
        artist: asset.metadata.artist_name,
        album: asset.metadata.playlist_name,
        duration: asset.metadata.duration,
    })
}

/// A part of the song's file.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Part {
    pub offset: u64,
    pub length: u64,
}

impl Part {
    /// As the header `Range` has it.
    pub fn range(self) -> String {
        format!("bytes={}-{}", self.offset, self.offset + self.length - 1)
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Playlist {
    pub media: String,
    /// The key's address, which the service wants back to license the song.
    pub key_uri: String,
    pub key_id: [u8; 16],
    /// What says how the sound is made up.
    pub setup: Part,
    pub pieces: Vec<Part>,
    /// Where each piece starts, in units of 100 ns.
    pub starts: Vec<i64>,
    /// In milliseconds.
    pub duration: i64,
}

fn attribute<'a>(line: &'a str, name: &str) -> Option<&'a str> {
    let (_, rest) = line.split_once(&format!("{name}=\""))?;
    rest.split('"').next()
}

fn part(text: &str) -> Option<Part> {
    let (length, offset) = text.trim().split_once('@')?;
    let (offset, length) = (offset.parse().ok()?, length.parse().ok()?);
    (length > 0).then_some(Part { offset, length })
}

/// `None` for a list of another make, such as one with several keys or files.
pub fn parse_playlist(text: &str, address: &str) -> Option<Playlist> {
    let (mut key, mut setup, mut media) = (None, None, None);
    let (mut pieces, mut starts, mut end) = (Vec::new(), Vec::new(), 0.0);
    let mut length = 0.0;
    for line in text.lines().map(str::trim) {
        if line.starts_with("#EXT-X-KEY:") {
            let uri = attribute(line, "URI")?;
            if key.replace(uri).is_some_and(|known| known != uri) {
                return None;
            }
        } else if line.starts_with("#EXT-X-MAP:") {
            setup = part(attribute(line, "BYTERANGE")?);
        } else if let Some(rest) = line.strip_prefix("#EXTINF:") {
            length = rest.split(',').next()?.trim().parse::<f64>().ok()?;
        } else if let Some(rest) = line.strip_prefix("#EXT-X-BYTERANGE:") {
            pieces.push(part(rest)?);
            starts.push((end * TICKS_PER_SECOND as f64) as i64);
            end += length;
        } else if !line.is_empty()
            && !line.starts_with('#')
            && media.replace(line).is_some_and(|known| known != line)
        {
            return None;
        }
    }
    let key_uri = key?;
    let key_id = decode_base64(key_uri.strip_prefix("data:;base64,")?)?;
    Some(Playlist {
        media: Url::parse(address).ok()?.join(media?).ok()?.into(),
        key_uri: key_uri.to_owned(),
        key_id: key_id.try_into().ok()?,
        setup: setup?,
        starts,
        duration: (end * 1000.0) as i64,
        pieces: Some(pieces).filter(|p| !p.is_empty())?,
    })
}

/// What tells `PlayReady` which key the song needs, in the box that a file has it in.
pub fn protection_data(key_id: &[u8; 16]) -> Vec<u8> {
    // Its own order of the bytes.
    let mut id = *key_id;
    for (a, b) in [(0, 3), (1, 2), (4, 5), (6, 7)] {
        id.swap(a, b);
    }
    let id = encode_base64(&id);
    let header = format!(
        "<WRMHEADER xmlns=\"http://schemas.microsoft.com/DRM/2007/03/PlayReadyHeader\" \
         version=\"4.3.0.0\"><DATA><PROTECTINFO><KIDS><KID ALGID=\"AESCTR\" VALUE=\"{id}\"></KID>\
         </KIDS></PROTECTINFO></DATA></WRMHEADER>"
    );
    let header: Vec<u8> = header.encode_utf16().flat_map(u16::to_le_bytes).collect();
    let mut object = (header.len() as u32 + 10).to_le_bytes().to_vec();
    // One record, of the kind that holds a header.
    for number in [1, 1, header.len() as u16] {
        object.extend(number.to_le_bytes());
    }
    object.extend(header);
    let mut data = (object.len() as u32 + 32).to_be_bytes().to_vec();
    data.extend(b"pssh\0\0\0\0");
    data.extend(PLAYREADY);
    data.extend((object.len() as u32).to_be_bytes());
    data.extend(object);
    data
}

/// What the service wants to see of the system's request for a license.
pub fn challenge_of(message: &[u8]) -> Option<String> {
    let units = message.chunks_exact(2);
    let text: Vec<u16> = units.map(|c| u16::from_le_bytes([c[0], c[1]])).collect();
    let text = String::from_utf16_lossy(&text);
    let (_, rest) = text.split_once("<Challenge")?;
    let (_, rest) = rest.split_once('>')?;
    let (challenge, _) = rest.split_once("</Challenge>")?;
    Some(challenge.to_owned())
}

/// How the sound in the pieces is made up.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SoundFormat {
    pub rate: u32,
    pub channels: u16,
    /// The settings of the AAC decoder.
    pub config: Vec<u8>,
    marker: usize,
    scale: u64,
    size: u32,
    duration: u32,
}

/// A few hundredths of a second of sound, as encrypted as it came.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SoundSample {
    pub start: usize,
    pub length: usize,
    /// In units of 100 ns, as is `duration`.
    pub time: i64,
    pub duration: i64,
    /// What the key is used with; empty when the sample is not encrypted.
    pub marker: Vec<u8>,
    /// How many bytes are plain and how many encrypted, in turn; empty when all are encrypted.
    pub map: Vec<u32>,
}

/// Some seconds of the song.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SoundPiece {
    pub bytes: Vec<u8>,
    pub samples: Vec<SoundSample>,
}

fn number(bytes: &[u8], at: usize, length: usize) -> Option<u64> {
    let bytes = bytes.get(at..at.checked_add(length)?)?;
    Some(bytes.iter().fold(0, |sum, b| sum << 8 | u64::from(*b)))
}

/// Reads one number after another.
struct Reader<'a>(&'a [u8], usize);

impl Reader<'_> {
    fn next(&mut self, length: usize) -> Option<u64> {
        let value = number(self.0, self.1, length)?;
        self.1 += length;
        Some(value)
    }
}

/// The boxes from `at` to `end`: their names, and where the insides of each start and end.
fn boxes(bytes: &[u8], mut at: usize, end: usize) -> Vec<([u8; 4], usize, usize)> {
    let mut found = Vec::new();
    while let Some(length) = number(bytes, at, 4) {
        let length = length as usize;
        if length < 8 || end.min(bytes.len()).saturating_sub(at) < length {
            break;
        }
        let name = [bytes[at + 4], bytes[at + 5], bytes[at + 6], bytes[at + 7]];
        found.push((name, at + 8, at + length));
        at += length;
        if at + 8 > end {
            break;
        }
    }
    found
}

fn find(bytes: &[u8], (at, end): (usize, usize), path: &[&[u8; 4]]) -> Option<(usize, usize)> {
    let mut place = (at, end);
    for name in path {
        let inside = boxes(bytes, place.0, place.1);
        let (_, start, end) = inside.into_iter().find(|(n, ..)| n == *name)?;
        place = (start, end);
    }
    Some(place)
}

/// Where a part of the decoder's settings starts, and its length.
fn descriptor(bytes: &[u8], mut at: usize) -> Option<(usize, usize)> {
    let mut length = 0;
    loop {
        at += 1;
        let byte = *bytes.get(at)?;
        length = length << 7 | usize::from(byte & 0x7F);
        if byte & 0x80 == 0 {
            return Some((at + 1, length));
        }
    }
}

impl SoundFormat {
    /// Reads it from the start of the song's file.
    pub fn parse(bytes: &[u8]) -> Option<Self> {
        let all = (0, bytes.len());
        let media = find(bytes, all, &[b"moov", b"trak", b"mdia"])?;
        let (head, _) = find(bytes, media, &[b"mdhd"])?;
        let is_long = *bytes.get(head)? == 1;
        let scale = number(bytes, head + if is_long { 20 } else { 12 }, 4)?;
        let (start, end) = find(bytes, media, &[b"minf", b"stbl", b"stsd"])?;
        let (start, end) = find(bytes, (start + 8, end), &[b"enca"])?;
        let channels = number(bytes, start + 16, 2)? as u16;
        let rate = (number(bytes, start + 24, 4)? >> 16) as u32;
        let inside = (start + 28, end);
        let (codec, _) = find(bytes, inside, &[b"esds"])?;
        let (stream, _) = descriptor(bytes, codec + 4)?;
        let (decoder, _) = descriptor(bytes, stream + 3)?;
        let (config, length) = descriptor(bytes, decoder + 13)?;
        let (key, _) = find(bytes, inside, &[b"sinf", b"schi", b"tenc"])?;
        let marker = usize::from(*bytes.get(key + 7)?);
        let defaults = find(bytes, all, &[b"moov", b"mvex", b"trex"]);
        let default = |at| defaults.and_then(|(start, _)| number(bytes, start + at, 4));
        let is_usable = scale > 0 && rate > 0 && channels > 0 && matches!(marker, 8 | 16);
        is_usable.then_some(Self {
            rate,
            channels,
            config: bytes.get(config..config + length)?.to_vec(),
            marker,
            scale,
            duration: default(12).unwrap_or(0) as u32,
            size: default(16).unwrap_or(0) as u32,
        })
    }

    /// Reads a piece of the song. `None` when it is damaged.
    pub fn piece(&self, bytes: Vec<u8>) -> Option<SoundPiece> {
        let mut samples = Vec::new();
        for (name, start, end) in boxes(&bytes, 0, bytes.len()) {
            if &name == b"moof" {
                self.fragment(&bytes, (start, end), &mut samples)?;
            }
        }
        (!samples.is_empty()).then_some(SoundPiece { bytes, samples })
    }

    fn fragment(
        &self,
        bytes: &[u8],
        place: (usize, usize),
        samples: &mut Vec<SoundSample>,
    ) -> Option<()> {
        let track = find(bytes, place, &[b"traf"])?;
        let mut head = Reader(bytes, find(bytes, track, &[b"tfhd"])?.0);
        let flags = head.next(4)?;
        head.next(4)?;
        if flags & 1 != 0 {
            head.next(8)?;
        }
        if flags & 2 != 0 {
            head.next(4)?;
        }
        let (mut duration, mut size) = (u64::from(self.duration), u64::from(self.size));
        if flags & 8 != 0 {
            duration = head.next(4)?;
        }
        if flags & 0x10 != 0 {
            size = head.next(4)?;
        }
        let (at, _) = find(bytes, track, &[b"tfdt"])?;
        let is_long = *bytes.get(at)? == 1;
        let mut time = number(bytes, at + 4, if is_long { 8 } else { 4 })?;
        let mut markers = self.markers(bytes, track)?.into_iter();

        // The addresses count from the fragment's own start, with its name and length.
        let mut from = place.0 - 8;
        let runs = boxes(bytes, track.0, track.1);
        for (_, at, _) in runs.into_iter().filter(|(name, ..)| name == b"trun") {
            let mut run = Reader(bytes, at);
            let flags = run.next(4)?;
            let count = run.next(4)?;
            if flags & 1 != 0 {
                from = place.0 - 8 + run.next(4)? as usize;
            }
            if flags & 4 != 0 {
                run.next(4)?;
            }
            for _ in 0..count {
                let (mut length, mut bytes_long) = (duration, size);
                if flags & 0x100 != 0 {
                    length = run.next(4)?;
                }
                if flags & 0x200 != 0 {
                    bytes_long = run.next(4)?;
                }
                for flag in [0x400, 0x800] {
                    if flags & flag != 0 {
                        run.next(4)?;
                    }
                }
                let sample = from..from.checked_add(bytes_long as usize)?;
                bytes.get(sample.clone())?;
                let (marker, map) = markers.next().unwrap_or_default();
                samples.push(SoundSample {
                    start: from,
                    length: sample.len(),
                    time: self.ticks(time),
                    duration: self.ticks(time + length) - self.ticks(time),
                    marker,
                    map,
                });
                from = sample.end;
                time += length;
            }
        }
        Some(())
    }

    /// What each sample's key is used with, and which of its bytes are encrypted.
    fn markers(&self, bytes: &[u8], track: (usize, usize)) -> Option<Vec<(Vec<u8>, Vec<u32>)>> {
        let Some((at, _)) = find(bytes, track, &[b"senc"]) else {
            return Some(Vec::new());
        };
        let mut list = Reader(bytes, at);
        let has_maps = list.next(4)? & 2 != 0;
        let count = list.next(4)?;
        let mut markers = Vec::new();
        for _ in 0..count {
            let marker = bytes.get(list.1..list.1 + self.marker)?.to_vec();
            list.1 += self.marker;
            let mut map = Vec::new();
            if has_maps {
                for _ in 0..list.next(2)? {
                    map.push(list.next(2)? as u32);
                    map.push(list.next(4)? as u32);
                }
            }
            markers.push((marker, map));
        }
        Some(markers)
    }

    fn ticks(&self, time: u64) -> i64 {
        (u128::from(time) * u128::from(TICKS_PER_SECOND) / u128::from(self.scale)) as i64
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;

    fn boxed(name: &[u8; 4], inside: &[&[u8]]) -> Vec<u8> {
        let inside = inside.concat();
        let mut bytes = (inside.len() as u32 + 8).to_be_bytes().to_vec();
        bytes.extend(name);
        bytes.extend(inside);
        bytes
    }

    /// The start of a song's file: 44.1 kHz stereo, with markers of 8 bytes.
    pub(crate) fn setup() -> Vec<u8> {
        let mut head = vec![0; 24];
        head[12..16].copy_from_slice(&44_100_u32.to_be_bytes());
        let mut entry = vec![0; 28];
        entry[17] = 2;
        entry[24..26].copy_from_slice(&44_100_u16.to_be_bytes());
        let mut codec = vec![0, 0, 0, 0, 3, 22, 0, 0, 0, 4, 17];
        codec.extend([0; 13]);
        codec.extend([5, 2, 0x12, 0x10]);
        let mut key = vec![0; 24];
        key[7] = 8;
        let protection = boxed(b"sinf", &[&boxed(b"schi", &[&boxed(b"tenc", &[&key])])]);
        let entry = boxed(b"enca", &[&entry, &boxed(b"esds", &[&codec]), &protection]);
        let table = boxed(b"stbl", &[&boxed(b"stsd", &[&[0; 8], &entry])]);
        let media = boxed(
            b"mdia",
            &[&boxed(b"mdhd", &[&head]), &boxed(b"minf", &[&table])],
        );
        boxed(b"moov", &[&boxed(b"trak", &[&media])])
    }

    /// Two samples of 1024 frames, the second partly plain, that start one second in.
    pub(crate) fn piece() -> Vec<u8> {
        let head = boxed(b"tfhd", &[&[0, 2, 0, 0], &1_u32.to_be_bytes()]);
        let time = boxed(b"tfdt", &[&[0; 4], &44_100_u32.to_be_bytes()]);
        let markers = [
            &[0, 0, 0, 2, 0, 0, 0, 2][..],
            &[1; 8],
            &[0, 1, 0, 0, 0, 0, 0, 3],
            &[2; 8],
            &[0, 1, 0, 2, 0, 0, 0, 2],
        ]
        .concat();
        let markers = boxed(b"senc", &[&markers]);
        let run = |offset: u32| {
            let words = [0x301, 2, offset, 1024, 3, 1024, 4];
            let bytes: Vec<u8> = words.iter().flat_map(|w: &u32| w.to_be_bytes()).collect();
            boxed(b"trun", &[&bytes])
        };
        let whole = |offset| {
            boxed(
                b"moof",
                &[&boxed(b"traf", &[&head, &time, &markers, &run(offset)])],
            )
        };
        let length = whole(0).len() as u32;
        [whole(length + 8), boxed(b"mdat", &[b"abcdefg"])].concat()
    }

    pub(crate) const PLAYLIST: &str = "#EXTM3U\n\
        #EXT-X-KEY:METHOD=ISO-23001-7,URI=\"data:;base64,AAECAwQFBgcICQoLDA0ODw==\",KEYFORMAT=\"x\"\n\
        #EXT-X-MAP:URI=\"song.mp4\",BYTERANGE=\"700@0\"\n\
        #EXTINF:9.5,\n#EXT-X-BYTERANGE:300@700\nsong.mp4\n\
        #EXTINF:4.25,\n#EXT-X-BYTERANGE:200@1000\nsong.mp4\n#EXT-X-ENDLIST\n";

    #[test]
    fn an_offer_has_the_song_that_windows_plays() {
        let asset = |flavor: &str| {
            serde_json::json!({ "flavor": flavor, "URL": format!("https://a.test/{flavor}"),
                "metadata": { "itemName": "Song", "artistName": "Singer", "playlistName": "Album",
                    "duration": 174_313 } })
        };
        let answer = |assets| {
            let song = serde_json::json!({ "songList": [{ "assets": [assets],
                "hls-key-server-url": "https://a.test/license" }] });
            parse_offer(song.to_string().as_bytes())
        };
        let offer = answer(asset("28:ctrp256")).expect("a song");
        assert_eq!(offer.playlist, "https://a.test/28:ctrp256");
        assert_eq!((offer.title.as_str(), offer.duration), ("Song", 174_313));
        assert!(answer(asset("30:cbcp256")).is_err());
        assert_eq!(
            parse_offer(br#"{ "failureType": "5002" }"#),
            Err("no song: \"5002\"".into())
        );
    }

    #[test]
    fn a_playlist_says_where_its_pieces_are() {
        let list = parse_playlist(PLAYLIST, "https://a.test/x/list.m3u8?key=1").expect("a list");
        assert_eq!(list.media, "https://a.test/x/song.mp4");
        assert_eq!(list.key_id, std::array::from_fn(|i| i as u8));
        assert_eq!(list.setup.range(), "bytes=0-699");
        assert_eq!(list.pieces[1].range(), "bytes=1000-1199");
        assert_eq!(list.starts, [0, 95_000_000]);
        assert_eq!(list.duration, 13_750);
    }

    #[test]
    fn a_playlist_of_another_make_is_left() {
        let address = "https://a.test/list.m3u8";
        for (from, to) in [
            ("data:;base64,", "skd://"),
            ("300@700\nsong.mp4", "300@700\nother.mp4"),
            ("#EXTINF:4.25", "#EXTINF:long"),
        ] {
            let text = PLAYLIST.replace(from, to);
            assert_eq!(parse_playlist(&text, address), None, "{to}");
        }
    }

    #[test]
    fn a_key_is_named_as_playready_wants_it() {
        let data = protection_data(&std::array::from_fn(|i| i as u8));
        assert_eq!(data.len(), number(&data, 0, 4).expect("a length") as usize);
        assert_eq!(&data[12..28], PLAYREADY);
        let text: Vec<u8> = data[42..].iter().copied().step_by(2).collect();
        let text = String::from_utf8(text).expect("a header");
        let id = encode_base64(&[3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15]);
        assert!(text.contains(&format!("VALUE=\"{id}\"")));
    }

    #[test]
    fn a_challenge_is_taken_out_of_the_message() {
        let message = |text: &str| text.encode_utf16().flat_map(u16::to_le_bytes).collect();
        let whole: Vec<u8> =
            message("<A><Challenge encoding=\"base64encoded\">YWJj</Challenge></A>");
        assert_eq!(challenge_of(&whole).as_deref(), Some("YWJj"));
        let other: Vec<u8> = message("<A></A>");
        assert_eq!(challenge_of(&other), None);
    }

    #[test]
    fn a_piece_is_read_with_its_markers() {
        let format = SoundFormat::parse(&setup()).expect("a format");
        assert_eq!((format.rate, format.channels), (44_100, 2));
        assert_eq!(format.config, [0x12, 0x10]);
        let piece = format.piece(piece()).expect("a piece");
        let [first, second] = &piece.samples[..] else {
            panic!("{:?}", piece.samples);
        };
        let sound = |s: &SoundSample| piece.bytes[s.start..s.start + s.length].to_vec();
        assert_eq!(
            (sound(first), sound(second)),
            (b"abc".into(), b"defg".into())
        );
        assert_eq!((first.time, second.time), (10_000_000, 10_232_199));
        assert_eq!(
            (first.marker.as_slice(), first.map.as_slice()),
            (&[1; 8][..], &[0, 3][..])
        );
        assert_eq!(second.map, [2, 2]);
    }

    #[test]
    fn a_damaged_file_is_refused_at_any_length() {
        let format = SoundFormat::parse(&setup()).expect("a format");
        let (setup, piece) = (setup(), piece());
        for length in 0..setup.len() {
            assert_eq!(SoundFormat::parse(&setup[..length]), None);
        }
        for length in 0..piece.len() {
            // It must not panic; without its sound there is nothing to play.
            assert_eq!(format.piece(piece[..length].to_vec()), None);
        }
    }
}
