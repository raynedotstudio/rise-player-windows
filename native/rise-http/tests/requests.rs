//! Requests to a small server on this computer.

use std::io::{Read, Write};
use std::net::{SocketAddr, TcpListener, TcpStream};
use std::sync::mpsc::{channel, Receiver};
use std::sync::Arc;
use std::time::{Duration, Instant};

use rise_core::streaming::client::{Request, Response};
use rise_http::{download, Failure, Http, ProxyScript};

/// Answers each connection's first request, which it is given whole.
fn serve(answer: impl Fn(&str, &mut TcpStream) + Send + Sync + 'static) -> SocketAddr {
    let listener = TcpListener::bind("127.0.0.1:0").expect("a port");
    let address = listener.local_addr().expect("an address");
    let answer = Arc::new(answer);
    std::thread::spawn(move || {
        for stream in listener.incoming() {
            let (Ok(mut stream), answer) = (stream, Arc::clone(&answer)) else {
                return;
            };
            std::thread::spawn(move || {
                let mut asked = Vec::new();
                let mut byte = [0; 1];
                while !asked.ends_with(b"\r\n\r\n") {
                    if !matches!(stream.read(&mut byte), Ok(1)) {
                        return;
                    }
                    asked.push(byte[0]);
                }
                let text = String::from_utf8_lossy(&asked).into_owned();
                let length = text.lines().find_map(|line| {
                    let (name, value) = line.split_once(':')?;
                    let is_length = name.eq_ignore_ascii_case("content-length");
                    is_length.then(|| value.trim().parse().ok())?
                });
                let mut body = vec![0; length.unwrap_or(0)];
                stream.read_exact(&mut body).expect("the body");
                answer(&(text + &String::from_utf8_lossy(&body)), &mut stream);
            });
        }
    });
    address
}

fn reply(stream: &mut TcpStream, status: &str, headers: &str, body: &[u8]) {
    let head = format!(
        "HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {}\r\n{headers}\r\n",
        body.len()
    );
    // The other end may have stopped listening.
    let _ = stream.write_all(head.as_bytes());
    let _ = stream.write_all(body);
}

fn start(proxy: Option<ProxyScript>) -> (Http, Receiver<(u64, Response)>) {
    let (sender, answers) = channel();
    let http = Http::new(proxy, move |id, response| {
        let _ = sender.send((id, response));
    });
    (http, answers)
}

fn ask(request: Request) -> Response {
    let (http, answers) = start(None);
    http.send(7, request);
    let (id, response) = answers
        .recv_timeout(Duration::from_secs(20))
        .expect("an answer");
    assert_eq!(id, 7);
    response
}

#[test]
fn a_request_arrives_whole_and_so_does_its_answer() {
    let server = serve(|asked, stream| {
        reply(
            stream,
            "201 Created",
            "Content-Type: Text/Plain; charset=utf-8\r\n",
            asked.as_bytes(),
        );
    });
    let url = format!("http://{server}/a?b=c");
    let request = Request::post(&url, "application/json", b"{}".to_vec())
        .header("Authorization", "Bearer x")
        .header("User-Agent", "Other");
    let answer = ask(request);
    assert_eq!((answer.status, answer.url.as_str()), (201, url.as_str()));
    assert_eq!(answer.media_type, "Text/Plain");
    let asked = String::from_utf8(answer.body).expect("text");
    let lower = asked.to_lowercase();
    assert!(asked.starts_with("POST /a?b=c HTTP/1.1"), "{asked}");
    assert!(lower.contains("authorization: bearer x"), "{asked}");
    assert!(lower.contains("content-type: application/json"), "{asked}");
    assert!(lower.contains("user-agent: other"), "{asked}");
    assert!(!asked.contains("RiseMediaPlayer"), "{asked}");
    assert!(asked.ends_with("\r\n\r\n{}"), "{asked}");
}

#[test]
fn an_error_has_its_status_and_a_dead_end_has_none() {
    let server = serve(|_, stream| reply(stream, "404 Not Found", "", b"gone"));
    let answer = ask(Request::get(format!("http://{server}/")));
    assert_eq!((answer.status, answer.body.as_slice()), (404, &b"gone"[..]));
    let closed = TcpListener::bind("127.0.0.1:0").and_then(|l| l.local_addr());
    let url = format!("http://{}/", closed.expect("an address"));
    assert_eq!(ask(Request::get(url)), Response::default());
    assert_eq!(ask(Request::get("not an address")), Response::default());
}

#[test]
fn a_long_answer_is_cut_and_a_packed_one_unpacked() {
    let server = serve(|asked, stream| {
        assert!(asked.to_lowercase().contains("accept-encoding: gzip"));
        let mut packed = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::default());
        packed.write_all(&[b'x'; 100_000]).expect("packed");
        let packed = packed.finish().expect("packed");
        reply(stream, "200 OK", "Content-Encoding: gzip\r\n", &packed);
    });
    let url = format!("http://{server}/");
    assert_eq!(ask(Request::get(&url)).body, [b'x'; 100_000]);
    assert_eq!(ask(Request::get(&url).at_most(10)).body, [b'x'; 10]);
}

#[test]
fn only_wanted_types_are_read() {
    let server = serve(|_, stream| {
        reply(stream, "200 OK", "Content-Type: audio/mpeg\r\n", b"sound");
    });
    let mut request = Request::get(format!("http://{server}/"));
    request.only_types = vec!["text/".into()];
    let answer = ask(request.clone());
    assert_eq!((answer.status, answer.body.len()), (200, 0));
    assert_eq!(answer.media_type, "audio/mpeg");
    request.only_types.push("AUDIO".into());
    assert_eq!(ask(request).body, b"sound");
}

#[test]
fn redirects_are_followed_but_not_for_ever() {
    let server = serve(|asked, stream| {
        let steps = asked.split(['/', ' ']).nth(2).and_then(|n| n.parse().ok());
        match steps {
            Some(0) | None => reply(stream, "200 OK", "", b"here"),
            Some(n) => reply(
                stream,
                "302 Found",
                &format!("Location: /{}\r\n", n - 1),
                b"",
            ),
        }
    });
    let answer = ask(Request::get(format!("http://{server}/5")));
    assert_eq!((answer.status, answer.body.as_slice()), (200, &b"here"[..]));
    assert_eq!(answer.url, format!("http://{server}/0"));
    let answer = ask(Request::get(format!("http://{server}/6")));
    assert_eq!((answer.status, answer.body.len()), (302, 0));
}

#[test]
fn a_slow_answer_is_given_up_on_in_time() {
    let server = serve(|_, stream| {
        let _ = stream.write_all(b"HTTP/1.1 200 OK\r\nContent-Length: 9\r\n\r\nhalf");
        std::thread::sleep(Duration::from_secs(5));
    });
    let mut request = Request::get(format!("http://{server}/"));
    request.timeout_ms = Some(300);
    let since = Instant::now();
    assert_eq!(ask(request), Response::default());
    assert!(since.elapsed() < Duration::from_secs(3));
}

#[test]
fn what_is_abandoned_or_closed_is_never_answered() {
    let server = serve(|_, _| std::thread::sleep(Duration::from_secs(5)));
    let (http, answers) = start(None);
    http.send(1, Request::get(format!("http://{server}/")));
    http.wait(2, 60_000);
    http.wait(3, 100);
    assert!(http.abandon(1));
    assert!(!http.abandon(1));
    let (id, answer) = answers
        .recv_timeout(Duration::from_secs(10))
        .expect("the short wait");
    assert_eq!((id, answer), (3, Response::default()));
    assert!(!http.abandon(3));
    let since = Instant::now();
    http.close();
    assert!(since.elapsed() < Duration::from_secs(4));
    http.wait(4, 0);
    assert!(answers.recv_timeout(Duration::from_millis(300)).is_err());
}

#[test]
fn closing_waits_for_an_answer_that_is_being_given() {
    let (started, is_started) = channel();
    let (done, is_done) = channel();
    let http = Http::new(None, move |_, _| {
        let _ = started.send(());
        std::thread::sleep(Duration::from_millis(400));
        let _ = done.send(());
    });
    http.wait(1, 0);
    is_started
        .recv_timeout(Duration::from_secs(10))
        .expect("started");
    http.close();
    is_done.try_recv().expect("over before it closed");
}

#[test]
fn offline_only_what_matters_is_tried() {
    let server = serve(|_, stream| reply(stream, "200 OK", "", b""));
    let mut extra = Request::get(format!("http://{server}/"));
    extra.is_extra = true;
    let (http, answers) = start(None);
    let status = |online, request: &Request| {
        http.set_online(online);
        http.send(1, request.clone());
        let answer = answers.recv_timeout(Duration::from_secs(10));
        answer.expect("an answer").1.status
    };
    assert_eq!(status(false, &extra), 0);
    assert_eq!(status(true, &extra), 200);
    extra.is_extra = false;
    assert_eq!(status(false, &extra), 200);
}

#[test]
fn a_script_can_choose_the_proxy() {
    let server = serve(|asked, stream| reply(stream, "200 OK", "", asked.as_bytes()));
    let proxy = format!("http://{server}").parse().ok();
    let (http, answers) = start(Some(Arc::new(move |_| proxy.clone())));
    http.send(1, Request::get("http://elsewhere.invalid/page"));
    let answer = answers.recv_timeout(Duration::from_secs(20));
    let asked = String::from_utf8(answer.expect("an answer").1.body).expect("text");
    assert!(
        asked.starts_with("GET http://elsewhere.invalid/page HTTP/1.1"),
        "{asked}"
    );
}

#[test]
fn a_large_file_is_downloaded_or_leaves_nothing() {
    let folder = std::env::temp_dir().join(format!("rise-download-{}", std::process::id()));
    let (path, part) = (
        folder.join("in").join("a.ipsw"),
        folder.join("in").join("a.ipsw.part"),
    );
    let whole: Vec<u8> = (0..3_000_000_u32).map(|n| n.to_le_bytes()[0]).collect();
    let body = whole.clone();
    let server = serve(move |asked, stream| match asked {
        asked if asked.contains("/whole") => reply(stream, "200 OK", "", &body),
        asked if asked.contains("/cut") => {
            let _ = stream.write_all(b"HTTP/1.1 200 OK\r\nContent-Length: 90\r\n\r\nshort");
        }
        asked if asked.contains("/quiet") => std::thread::sleep(Duration::from_secs(5)),
        _ => reply(stream, "404 Not Found", "", b"no"),
    });
    let at = |page: &str| format!("http://{server}/{page}");

    let mut last = (0, None);
    let done = download(&at("whole"), &path, None, |received, total| {
        assert!(received >= last.0);
        last = (received, total);
        true
    });
    assert_eq!(done, Ok(()));
    assert_eq!(last, (3_000_000, Some(3_000_000)));
    assert!(std::fs::read(&path).expect("the file") == whole);

    for page in ["cut", "gone"] {
        let failed = download(&at(page), &path, None, |_, _| true);
        assert!(matches!(failed, Err(Failure::Failed(why)) if !why.contains("127.0.0.1")));
        assert!(!part.exists());
    }
    let since = Instant::now();
    let stopped = download(&at("quiet"), &path, None, |_, _| false);
    assert_eq!(stopped, Err(Failure::Stopped));
    assert!(since.elapsed() < Duration::from_secs(3));
    let stopped = download(&at("whole"), &path, None, |received, _| received == 0);
    assert_eq!(stopped, Err(Failure::Stopped));
    assert!(!part.exists());
    // What was there before is still whole.
    assert!(std::fs::read(&path).expect("the file") == whole);
    std::fs::remove_dir_all(&folder).expect("removed");
}
