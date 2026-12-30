//! DLNA: devices answer a call to the whole network, and are then told to fetch an address. A file
//! of this computer gets one for as long as it is cast.

use super::{Device, Problem, Seen, Tell};
use quick_xml::escape::escape;
use quick_xml::events::Event;
use std::fs::File;
use std::io::{self, BufRead, BufReader, Read, Seek, SeekFrom, Write};
use std::net::{IpAddr, SocketAddr, TcpListener, TcpStream, ToSocketAddrs, UdpSocket};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

const SERVICE: &str = "urn:schemas-upnp-org:service:AVTransport:1";
const WAIT: Duration = Duration::from_secs(5);
/// A description or an answer is a few kilobytes.
const MOST: u64 = 1 << 20;

/// Looks for devices until it is dropped.
#[derive(Debug)]
pub struct Look {
    is_over: Arc<AtomicBool>,
}

impl Look {
    /// `tell` is called on any thread, each time something has changed.
    pub fn start(tell: Tell) -> Result<Self, String> {
        let socket = UdpSocket::bind("0.0.0.0:0").map_err(|error| error.to_string())?;
        socket
            .set_read_timeout(Some(Duration::from_millis(250)))
            .map_err(|error| error.to_string())?;
        let is_over = Arc::new(AtomicBool::new(false));
        let ends = Arc::clone(&is_over);
        std::thread::spawn(move || look(&socket, &ends, &tell));
        Ok(Self { is_over })
    }
}

impl Drop for Look {
    fn drop(&mut self) {
        self.is_over.store(true, Ordering::Relaxed);
    }
}

/// Asks every ten seconds. A device that has not answered three times in a row has gone.
fn look(socket: &UdpSocket, is_over: &AtomicBool, tell: &Tell) {
    const EVERY: Duration = Duration::from_secs(10);
    let question = format!(
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {SERVICE}\r\n\r\n"
    );
    let mut known: Vec<(Device, Instant)> = Vec::new();
    let mut seen = Seen {
        devices: Vec::new(),
        is_looking: true,
    };
    let started = Instant::now();
    let mut asked: Option<Instant> = None;
    let mut buffer = [0; 2048];
    while !is_over.load(Ordering::Relaxed) {
        if !asked.is_some_and(|at| at.elapsed() < EVERY) {
            // Without a network there is nobody to find, and there may be one later.
            let _ = socket.send_to(question.as_bytes(), "239.255.255.250:1900");
            asked = Some(Instant::now());
        }
        if let Ok((length, from)) = socket.recv_from(&mut buffer) {
            let answer = String::from_utf8_lossy(&buffer[..length]);
            if let Some(place) = header(&answer, "location").filter(|place| is_at(place, from)) {
                if let Some(entry) = known.iter_mut().find(|(device, _)| device.id == place) {
                    entry.1 = Instant::now();
                } else if let Ok(found) = Renderer::read(place) {
                    let device = Device {
                        id: place.to_owned(),
                        name: found.name,
                    };
                    known.push((device, Instant::now()));
                }
            }
        }
        known.retain(|(_, at)| at.elapsed() < EVERY * 3 + EVERY / 2);
        let now = Seen {
            devices: known.iter().map(|(device, _)| device.clone()).collect(),
            is_looking: started.elapsed() < Duration::from_secs(4),
        };
        if now != seen && !is_over.load(Ordering::Relaxed) {
            tell(&now);
            seen = now;
        }
    }
}

/// Whether an address is that of whoever sent it. Anybody can answer, so nobody can send us on.
fn is_at(address: &str, from: SocketAddr) -> bool {
    Address::parse(address)
        .and_then(|address| address.host.parse::<IpAddr>().ok())
        .is_some_and(|host| host == from.ip())
}

fn header<'a>(message: &'a str, name: &str) -> Option<&'a str> {
    message.lines().find_map(|line| {
        let (found, value) = line.split_once(':')?;
        found
            .trim()
            .eq_ignore_ascii_case(name)
            .then_some(value.trim())
    })
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct Address {
    host: String,
    port: u16,
    path: String,
}

impl Address {
    fn parse(text: &str) -> Option<Self> {
        let rest = text.strip_prefix("http://")?;
        let (place, path) = rest.split_at(rest.find('/').unwrap_or(rest.len()));
        let (host, port) = match place.rsplit_once(':') {
            Some((host, port)) if !port.ends_with(']') => (host, port.parse().ok()?),
            _ => (place, 80),
        };
        // They end up in a request, where a line of its own would be something else.
        if host.is_empty() || text.contains(['\r', '\n', ' ']) {
            return None;
        }
        Some(Self {
            host: host.to_owned(),
            port,
            path: if path.is_empty() { "/" } else { path }.to_owned(),
        })
    }

    /// Another address, as a page at this one writes it.
    fn join(&self, link: &str) -> Option<Self> {
        if link.contains("://") {
            return Self::parse(link);
        }
        let path = if link.starts_with('/') {
            link.to_owned()
        } else {
            let folder = &self.path[..=self.path.rfind('/')?];
            format!("{folder}{link}")
        };
        Self::parse(&format!("http://{}:{}{path}", self.host, self.port))
    }

    fn connect(&self) -> io::Result<TcpStream> {
        let place = (self.host.as_str(), self.port)
            .to_socket_addrs()?
            .next()
            .ok_or(io::ErrorKind::NotFound)?;
        let stream = TcpStream::connect_timeout(&place, WAIT)?;
        stream.set_read_timeout(Some(WAIT))?;
        stream.set_write_timeout(Some(WAIT))?;
        Ok(stream)
    }

    /// Sends a request and gives the body of the answer. HTTP 1.0, so that it comes in one piece.
    fn send(&self, method: &str, headers: &str, body: &str) -> io::Result<String> {
        let mut stream = self.connect()?;
        write!(
            stream,
            "{method} {} HTTP/1.0\r\nHost: {}:{}\r\nConnection: close\r\nContent-Length: {}\r\n{headers}\r\n{body}",
            self.path,
            self.host,
            self.port,
            body.len()
        )?;
        let mut reader = BufReader::new(stream.take(MOST));
        let mut status = String::new();
        reader.read_line(&mut status)?;
        let mut length = None;
        loop {
            let mut line = String::new();
            if reader.read_line(&mut line)? == 0 || line.trim().is_empty() {
                break;
            }
            length = length.or_else(|| header(&line, "content-length")?.parse::<u64>().ok());
        }
        let mut answer = Vec::new();
        // Some devices leave the connection open all the same.
        reader
            .take(length.unwrap_or(MOST))
            .read_to_end(&mut answer)?;
        if status.split_whitespace().nth(1) != Some("200") {
            return Err(io::Error::other(format!(
                "the device answered {}",
                status.trim()
            )));
        }
        Ok(String::from_utf8_lossy(&answer).into_owned())
    }
}

/// A device that plays what it is told to.
#[derive(Debug, PartialEq, Eq)]
struct Renderer {
    name: String,
    control: Address,
}

impl Renderer {
    fn read(place: &str) -> io::Result<Self> {
        let place = Address::parse(place).ok_or(io::ErrorKind::InvalidInput)?;
        let description = place.send("GET", "", "")?;
        Self::parse(&description, &place).ok_or_else(|| io::ErrorKind::InvalidData.into())
    }

    fn parse(description: &str, place: &Address) -> Option<Self> {
        let mut reader = quick_xml::Reader::from_str(description);
        let (mut tag, mut name, mut base) = (Vec::new(), None, None);
        let (mut kind, mut link, mut control) = (String::new(), String::new(), None);
        loop {
            match reader.read_event().ok()? {
                Event::Start(start) => tag = start.local_name().as_ref().to_vec(),
                Event::Text(text) => {
                    let text = text.unescape().ok()?.trim().to_owned();
                    match tag.as_slice() {
                        // The first is that of the device as a whole.
                        b"friendlyName" if name.is_none() => name = Some(text),
                        b"URLBase" => base = Address::parse(&text),
                        b"serviceType" => kind = text,
                        b"controlURL" => link = text,
                        _ => {}
                    }
                }
                Event::End(end) => {
                    if end.local_name().as_ref() == b"service" && kind.contains(":AVTransport:") {
                        control.get_or_insert_with(|| std::mem::take(&mut link));
                    }
                    tag.clear();
                }
                Event::Eof => break,
                _ => {}
            }
        }
        Some(Self {
            name: name?,
            control: base.as_ref().unwrap_or(place).join(&control?)?,
        })
    }

    fn tell(&self, action: &str, arguments: &str) -> io::Result<()> {
        let body = format!(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{SERVICE}\"><InstanceID>0</InstanceID>{arguments}</u:{action}></s:Body></s:Envelope>"
        );
        let headers = format!(
            "Content-Type: text/xml; charset=\"utf-8\"\r\nSOAPAction: \"{SERVICE}#{action}\"\r\n"
        );
        self.control.send("POST", &headers, &body).map(drop)
    }
}

/// What is cast now. The file is given out until this is dropped.
#[derive(Debug)]
struct Cast {
    renderer: Renderer,
    _file: Option<Shared>,
}

static NOW: Mutex<Option<Cast>> = Mutex::new(None);

/// Plays something on a device, in place of what was cast before. Waits for the device.
pub fn cast(id: &str, path: &str) -> Result<(), Problem> {
    stop();
    let renderer = Renderer::read(id).map_err(|_| Problem::Gone)?;
    let refused = |error: io::Error| Problem::Refused(error.to_string());
    let file = if path.contains("://") {
        None
    } else {
        Some(Shared::start(Path::new(path), &renderer.control).map_err(refused)?)
    };
    let address = file.as_ref().map_or(path, |file| &file.address);
    let kind = kind_of(path);
    let class = match kind.split('/').next() {
        Some("video") => "videoItem",
        _ => "audioItem.musicTrack",
    };
    let name = Path::new(path).file_stem().unwrap_or_default();
    // Televisions want to know what it is before they fetch it.
    let about = format!(
        "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\"><item id=\"0\" parentID=\"-1\" restricted=\"1\"><dc:title>{}</dc:title><upnp:class>object.item.{class}</upnp:class><res protocolInfo=\"http-get:*:{kind}:*\">{}</res></item></DIDL-Lite>",
        escape(name.to_string_lossy()),
        escape(address)
    );
    let what = format!(
        "<CurrentURI>{}</CurrentURI><CurrentURIMetaData>{}</CurrentURIMetaData>",
        escape(address),
        escape(about.as_str())
    );
    renderer
        .tell("SetAVTransportURI", &what)
        .and_then(|()| renderer.tell("Play", "<Speed>1</Speed>"))
        .map_err(refused)?;
    *NOW.lock().unwrap_or_else(PoisonError::into_inner) = Some(Cast {
        renderer,
        _file: file,
    });
    Ok(())
}

/// Ends it, and gives what went wrong with that.
pub fn stop() -> Option<String> {
    let cast = NOW.lock().unwrap_or_else(PoisonError::into_inner).take()?;
    let ended = cast.renderer.tell("Stop", "");
    ended.err().map(|error| error.to_string())
}

fn kind_of(path: &str) -> &'static str {
    let path = path.split(['?', '#']).next().unwrap_or(path);
    let ending = path.rsplit_once('.').map_or("", |(_, ending)| ending);
    match ending.to_ascii_lowercase().as_str() {
        "flac" => "audio/flac",
        "m4a" | "m4b" | "aac" | "alac" => "audio/mp4",
        "ogg" | "oga" | "opus" => "audio/ogg",
        "wav" => "audio/wav",
        "wma" => "audio/x-ms-wma",
        "aif" | "aiff" => "audio/aiff",
        "mp4" | "m4v" => "video/mp4",
        "mkv" => "video/x-matroska",
        "webm" => "video/webm",
        "mov" => "video/quicktime",
        "avi" => "video/x-msvideo",
        "wmv" => "video/x-ms-wmv",
        "ts" | "m2ts" | "mpg" | "mpeg" => "video/mpeg",
        _ => "audio/mpeg",
    }
}

/// One file, given to whoever knows its address.
#[derive(Debug)]
struct Shared {
    address: String,
    place: SocketAddr,
    is_over: Arc<AtomicBool>,
}

impl Shared {
    /// `to` is who it is for, which says by which of its addresses this computer is known there.
    fn start(path: &Path, to: &Address) -> io::Result<Self> {
        File::open(path)?;
        let towards = UdpSocket::bind("0.0.0.0:0")?;
        towards.connect((to.host.as_str(), to.port))?;
        let own = towards.local_addr()?.ip();
        let listener = TcpListener::bind((own, 0))?;
        let place = listener.local_addr()?;
        // Not to be guessed by others on the network.
        let secret =
            std::hash::BuildHasher::hash_one(&std::collections::hash_map::RandomState::new(), path);
        let ending = path.extension().unwrap_or_default().to_string_lossy();
        let ending: String = ending.chars().filter(char::is_ascii_alphanumeric).collect();
        let wanted = format!("/{secret:016x}.{ending}");
        let shared = Self {
            address: format!("http://{place}{wanted}"),
            place,
            is_over: Arc::new(AtomicBool::new(false)),
        };
        let (is_over, path) = (Arc::clone(&shared.is_over), path.to_owned());
        std::thread::spawn(move || {
            for stream in listener.incoming() {
                if is_over.load(Ordering::Relaxed) {
                    return;
                }
                let Ok(stream) = stream else { continue };
                let (is_over, path, wanted) =
                    (Arc::clone(&is_over), PathBuf::clone(&path), wanted.clone());
                // A device that hangs up early is how most of them end.
                std::thread::spawn(move || give(stream, &path, &wanted, &is_over));
            }
        });
        Ok(shared)
    }
}

impl Drop for Shared {
    fn drop(&mut self) {
        self.is_over.store(true, Ordering::Relaxed);
        // It waits for somebody to call.
        let _ = TcpStream::connect_timeout(&self.place, Duration::from_secs(1));
    }
}

fn give(stream: TcpStream, path: &Path, wanted: &str, is_over: &AtomicBool) -> io::Result<()> {
    stream.set_read_timeout(Some(WAIT))?;
    let mut request = Vec::new();
    let mut reader = BufReader::new(stream.try_clone()?.take(16 << 10));
    while !request.ends_with(b"\r\n\r\n") {
        if reader.read_until(b'\n', &mut request)? == 0 {
            return Ok(());
        }
    }
    let request = String::from_utf8_lossy(&request);
    let mut stream = stream;
    let mut first = request.split_whitespace();
    let (method, asked) = (first.next(), first.next());
    if asked != Some(wanted) || !matches!(method, Some("GET" | "HEAD")) {
        return stream.write_all(
            b"HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
        );
    }
    let mut file = File::open(path)?;
    let length = file.metadata()?.len();
    let range = header(&request, "range").and_then(|range| part(range, length));
    let (from, to) = range.unwrap_or((0, length));
    let status = match range {
        Some(_) => format!(
            "206 Partial Content\r\nContent-Range: bytes {from}-{}/{length}",
            to - 1
        ),
        None => "200 OK".to_owned(),
    };
    write!(
        stream,
        "HTTP/1.1 {status}\r\nContent-Type: {}\r\nContent-Length: {}\r\nAccept-Ranges: bytes\r\ntransferMode.dlna.org: Streaming\r\nConnection: close\r\n\r\n",
        kind_of(&path.to_string_lossy()),
        to - from
    )?;
    if method == Some("HEAD") {
        return Ok(());
    }
    file.seek(SeekFrom::Start(from))?;
    let mut file = file.take(to - from);
    let mut piece = vec![0; 64 << 10];
    while !is_over.load(Ordering::Relaxed) {
        let read = file.read(&mut piece)?;
        if read == 0 {
            break;
        }
        stream.write_all(&piece[..read])?;
    }
    Ok(())
}

/// From where to where a request wants it. `None` when it makes no sense: it then gets all of it.
fn part(range: &str, length: u64) -> Option<(u64, u64)> {
    let (from, to) = range.strip_prefix("bytes=")?.split_once('-')?;
    let part = if from.is_empty() {
        (length.saturating_sub(to.parse().ok()?), length)
    } else if to.is_empty() {
        (from.parse().ok()?, length)
    } else {
        let to: u64 = to.parse().ok()?;
        (from.parse().ok()?, to.saturating_add(1).min(length))
    };
    (part.0 < part.1).then_some(part)
}

#[cfg(test)]
mod tests {
    use super::*;

    const DESCRIPTION: &str = r#"<?xml version="1.0"?><root xmlns="urn:schemas-upnp-org:device-1-0"><device>
        <friendlyName>Tom &amp; Ann's TV</friendlyName><serviceList>
        <service><serviceType>urn:schemas-upnp-org:service:RenderingControl:1</serviceType><controlURL>/volume</controlURL></service>
        <service><serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType><controlURL>play</controlURL></service>
        </serviceList></device></root>"#;

    #[test]
    fn a_description_says_where_to_send_orders() {
        let place = Address::parse("http://10.0.0.2:8080/about/tv.xml").expect("an address");
        let found = Renderer::parse(DESCRIPTION, &place).expect("a renderer");
        assert_eq!(found.name, "Tom & Ann's TV");
        assert_eq!(found.control.path, "/about/play");
        assert_eq!(found.control.port, 8080);
        assert_eq!(Renderer::parse("<root/>", &place), None);
    }

    #[test]
    fn only_a_device_itself_says_where_it_is() {
        let from = "10.0.0.2:1900".parse().expect("a place");
        assert!(is_at("http://10.0.0.2:80/a", from));
        assert!(!is_at("http://10.0.0.3:80/a", from));
        assert!(!is_at("http://example.com/a", from));
    }

    #[test]
    fn a_part_of_a_file_can_be_asked_for() {
        assert_eq!(part("bytes=2-4", 10), Some((2, 5)));
        assert_eq!(part("bytes=2-", 10), Some((2, 10)));
        assert_eq!(part("bytes=-3", 10), Some((7, 10)));
        assert_eq!(part("bytes=2-400", 10), Some((2, 10)));
        assert_eq!(part("bytes=10-", 10), None);
        assert_eq!(part("nonsense", 10), None);
    }

    /// A device that notes what it is told, and fetches a part of what it is to play.
    #[test]
    fn a_file_reaches_a_device() {
        let path = std::env::temp_dir().join(format!("rise-cast-{}.flac", std::process::id()));
        std::fs::write(&path, b"0123456789").expect("written");
        let listener = TcpListener::bind("127.0.0.1:0").expect("a port");
        let id = format!("http://{}/tv.xml", listener.local_addr().expect("a place"));
        let device = std::thread::spawn(move || {
            let mut told = Vec::new();
            let mut fetched = String::new();
            while told.last().map(String::as_str) != Some("Stop") {
                let (mut stream, _) = listener.accept().expect("a call");
                let mut reader = BufReader::new(stream.try_clone().expect("a copy"));
                let (mut head, mut length) = (String::new(), 0);
                loop {
                    let mut line = String::new();
                    reader.read_line(&mut line).expect("a line");
                    if line.trim().is_empty() {
                        break;
                    }
                    if let Some(found) = header(&line, "content-length") {
                        length = found.parse().expect("a number");
                    }
                    head.push_str(&line);
                }
                let mut body = vec![0; length];
                reader.read_exact(&mut body).expect("a body");
                let body = String::from_utf8(body).expect("text");
                let mut answer = "";
                if head.starts_with("GET") {
                    answer = DESCRIPTION;
                } else {
                    let action = header(&head, "soapaction").expect("an action");
                    let action = action.trim_matches('"').rsplit('#').next().expect("a name");
                    if action == "SetAVTransportURI" {
                        let address = body.split("<CurrentURI>").nth(1).expect("an address");
                        let address = address.split('<').next().expect("an address");
                        let address = Address::parse(address).expect("an address");
                        fetched = address_part(&address);
                    }
                    told.push(action.to_owned());
                }
                write!(stream, "HTTP/1.0 200 OK\r\n\r\n{answer}").expect("answered");
            }
            (told, fetched)
        });
        cast(&id, path.to_str().expect("text")).expect("cast");
        assert_eq!(stop(), None);
        let (told, fetched) = device.join().expect("a device");
        assert_eq!(told, ["SetAVTransportURI", "Play", "Stop"]);
        assert!(
            fetched.contains("206") && fetched.ends_with("\r\n\r\n345"),
            "{fetched}"
        );
        assert!(fetched.contains("audio/flac"));
        let _ = std::fs::remove_file(path);
    }

    fn address_part(address: &Address) -> String {
        let mut stream = address.connect().expect("connected");
        write!(
            stream,
            "GET {} HTTP/1.1\r\nRange: bytes=3-5\r\n\r\n",
            address.path
        )
        .expect("asked");
        let mut all = String::new();
        stream.read_to_string(&mut all).expect("read");
        all
    }
}
