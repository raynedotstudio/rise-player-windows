//! Runs proxy scripts (PAC) where the system does not. A script is a program from the network, so
//! it can do nothing but look up names, and only for so long and with so much memory.

use std::net::{IpAddr, ToSocketAddrs, UdpSocket};
use std::sync::mpsc::sync_channel;
use std::sync::Mutex;
use std::time::{Duration, Instant};

use rquickjs::{Context, Function, Runtime};
use url::Url;

use crate::lock;
use crate::proxy::KEPT;

/// For fetching the script and running it. A request waits for this.
const PATIENCE: Duration = Duration::from_secs(6);
const FETCH_PATIENCE: Duration = Duration::from_secs(3);
const RUN_PATIENCE: Duration = Duration::from_secs(2);
/// More than any script; the longest have lists of thousands of names.
const MOST_SCRIPT_BYTES: usize = 4 << 20;
const MOST_MEMORY: usize = 64 << 20;
const MOST_STACK: usize = 512 << 10;

/// What scripts may call.
const TOOLS: &str = include_str!("script.js");

/// Runs the script at an address, for [`crate::ask_script`]. `None` when it is not an address.
pub fn script_runner(
    script: &str,
) -> Option<impl Fn(&str) -> Option<String> + Send + Sync + 'static> {
    let script = Url::parse(script).ok()?;
    let read = Mutex::<Option<(Instant, String)>>::default();
    Some(move |origin: &str| {
        let known = lock(&read).clone();
        let known = known.filter(|(since, _)| since.elapsed() < KEPT);
        let (script, origin) = (script.clone(), origin.to_owned());
        // This is asked from inside a runtime, which must not start another. A name that is looked
        // up can take longer than there is patience for, so it is not waited for either.
        let (sender, answer) = sync_channel(1);
        std::thread::spawn(move || {
            let text = match known {
                Some((_, text)) => Some(text),
                None => fetch(&script),
            };
            let found = text.as_deref().and_then(|text| run(text, &origin));
            let _ = sender.send((text, found));
        });
        let (text, found) = answer.recv_timeout(PATIENCE).ok()?;
        let mut read = lock(&read);
        if read
            .as_ref()
            .map_or(true, |(since, _)| since.elapsed() >= KEPT)
        {
            *read = text.map(|text| (Instant::now(), text));
        }
        found
    })
}

fn fetch(address: &Url) -> Option<String> {
    if address.scheme() == "file" {
        return std::fs::read_to_string(address.to_file_path().ok()?).ok();
    }
    let mut runtime = tokio::runtime::Builder::new_current_thread();
    runtime.enable_all().build().ok()?.block_on(async {
        // The way to the script cannot depend on the script.
        let client = reqwest::Client::builder().no_proxy();
        let client = client.timeout(FETCH_PATIENCE).build().ok()?;
        let answer = client.get(address.clone()).send().await.ok()?;
        let mut answer = answer.error_for_status().ok()?;
        let mut text = Vec::new();
        while let Some(chunk) = answer.chunk().await.ok()? {
            text.extend_from_slice(&chunk);
            if text.len() > MOST_SCRIPT_BYTES {
                return None;
            }
        }
        Some(String::from_utf8_lossy(&text).into_owned())
    })
}

/// What a script answers for an address.
fn run(script: &str, origin: &str) -> Option<String> {
    let mut address = Url::parse(origin).ok()?;
    address.set_path("/");
    let host = address.host_str()?.trim_matches(['[', ']']).to_owned();

    let runtime = Runtime::new().ok()?;
    runtime.set_memory_limit(MOST_MEMORY);
    runtime.set_max_stack_size(MOST_STACK);
    let since = Instant::now();
    runtime.set_interrupt_handler(Some(Box::new(move || since.elapsed() > RUN_PATIENCE)));
    let context = Context::full(&runtime).ok()?;
    context.with(|context| {
        let all = context.globals();
        all.set("lookUp", Function::new(context.clone(), look_up).ok()?)
            .ok()?;
        let own = Function::new(context.clone(), own_address).ok()?;
        all.set("myIpAddress", own).ok()?;
        context.eval::<(), _>(TOOLS).ok()?;
        // Many scripts were written for browsers that let such things pass.
        let mut options = rquickjs::context::EvalOptions::default();
        options.strict = false;
        context.eval_with_options::<(), _>(script, options).ok()?;
        let find: Function<'_> = all.get("FindProxyForURL").ok()?;
        find.call((address.as_str(), host)).ok()
    })
}

/// The IPv4 address of a name, which is all that scripts expect.
#[allow(clippy::needless_pass_by_value)] // It is called from a script.
fn look_up(host: String) -> Option<String> {
    let found = (host.as_str(), 0).to_socket_addrs().ok();
    let mut found = found.into_iter().flatten().map(|address| address.ip());
    found
        .find(IpAddr::is_ipv4)
        .map(|address| address.to_string())
}

/// The address this computer has in the network that leads outside.
fn own_address() -> String {
    let find = || {
        let socket = UdpSocket::bind("0.0.0.0:0").ok()?;
        // Nothing is sent by this: it only has the system choose a way.
        socket.connect("192.0.2.1:9").ok()?;
        Some(socket.local_addr().ok()?.ip().to_string())
    };
    find().unwrap_or_else(|| "127.0.0.1".into())
}

#[cfg(test)]
mod tests {
    use std::io::{Read, Write};
    use std::net::TcpListener;

    use super::*;
    use crate::ask_script;

    /// What a script gives when its answer is this.
    fn says(answer: &str) -> Option<String> {
        let script = format!("function FindProxyForURL(url, host) {{ return {answer}; }}");
        run(&script, "https://www.a.example:8443")
    }

    #[test]
    fn a_script_has_the_tools_it_expects() {
        assert_eq!(
            says("url + ' ' + host").as_deref(),
            Some("https://www.a.example:8443/ www.a.example")
        );
        for (question, answer) in [
            ("isPlainHostName('nas')", true),
            ("isPlainHostName(host)", false),
            ("dnsDomainIs(host, '.a.example')", true),
            ("dnsDomainIs(host, '.b.example')", false),
            ("localHostOrDomainIs('www', 'www.a.example')", true),
            ("localHostOrDomainIs('www.b', 'www.a.example')", false),
            ("dnsDomainLevels(host) == 2", true),
            ("shExpMatch(host, '*.a.exampl?')", true),
            ("shExpMatch(host, 'a.example')", false),
            ("shExpMatch('axb', 'a.b')", false),
            ("isInNet('10.1.2.3', '10.0.0.0', '255.0.0.0')", true),
            ("isInNet('192.168.1.1', '10.0.0.0', '255.0.0.0')", false),
            (
                "isInNet('no-such-name.invalid', '0.0.0.0', '0.0.0.0')",
                false,
            ),
            ("isResolvable('no-such-name.invalid')", false),
            ("isResolvable('127.0.0.1')", true),
            ("/^\\d+\\.\\d+\\.\\d+\\.\\d+$/.test(myIpAddress())", true),
            (
                "weekdayRange('SUN', 'SAT') && weekdayRange('SUN', 'SAT', 'GMT')",
                true,
            ),
            ("weekdayRange(D[n.getDay()])", true),
            ("weekdayRange(D[(n.getDay() + 1) % 7])", false),
            ("weekdayRange(D[(n.getDay() + 6) % 7], D[n.getDay()])", true),
            ("timeRange(0, 23)", true),
            ("timeRange(n.getHours())", true),
            (
                "timeRange((n.getHours() + 2) % 24, (n.getHours() + 3) % 24)",
                false,
            ),
            (
                "timeRange(0, 0, 23, 59) && timeRange(0, 0, 0, 23, 59, 59)",
                true,
            ),
            ("dateRange(1, 31) && dateRange('JAN', 'DEC')", true),
            ("dateRange(n.getDate()) && dateRange(n.getFullYear())", true),
            ("dateRange(M[(n.getMonth() + 1) % 12])", false),
            ("dateRange(1, 'JAN', 2020, 31, 'DEC', 2999, 'GMT')", true),
            ("dateRange(1, 'JAN', 2020, 31, 'DEC', 2021)", false),
            ("dateRange('JAN', 2020, 'DEC', 2999)", true),
        ] {
            let question = question
                .replace("D[", "'SUN MON TUE WED THU FRI SAT'.split(' ')[")
                .replace(
                    "M[",
                    "'JAN FEB MAR APR MAY JUN JUL AUG SEP OCT NOV DEC'.split(' ')[",
                )
                .replace("n.", "new Date().");
            let said = says(&format!("({question}) ? 'yes' : 'no'"));
            assert_eq!(
                said.as_deref(),
                Some(if answer { "yes" } else { "no" }),
                "{question}"
            );
        }
    }

    #[test]
    fn a_script_that_misbehaves_is_ended() {
        assert_eq!(says("null"), None);
        assert_eq!(says("missing()"), None);
        assert_eq!(run("not a script", "https://a.example"), None);
        let since = Instant::now();
        assert_eq!(says("(function () { while (true); })()"), None);
        assert!(since.elapsed() < RUN_PATIENCE * 2);
        assert_eq!(says("(function f() { return f() + 1; })()"), None);
        assert_eq!(
            says(
                "(function () { var a = []; while (true) a.push('x'.repeat(1e6) + a.length); })()"
            ),
            None
        );
    }

    #[test]
    fn a_script_is_fetched_once_and_asked() {
        let server = TcpListener::bind("127.0.0.1:0").expect("a port");
        let address = format!("http://{}/proxy.pac", server.local_addr().expect("address"));
        std::thread::spawn(move || {
            // Only one: a second request would find nobody.
            let mut stream = server.accept().expect("a connection").0;
            let _ = stream.read(&mut [0; 2048]);
            let body = "function FindProxyForURL(url, host) { return host == 'inside.example' ? 'DIRECT' : 'PROXY proxy.example:8080; DIRECT'; }";
            let head = format!(
                "HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: {}\r\n\r\n",
                body.len()
            );
            let _ = stream.write_all((head + body).as_bytes());
        });
        let script = ask_script(script_runner(&address).expect("an address"));
        let proxy = |address| script(&Url::parse(address).expect("an address"));
        // As a request asks, from inside a runtime.
        let runtime = tokio::runtime::Runtime::new().expect("a runtime");
        runtime.block_on(async {
            let outside = proxy("https://outside.example/a").expect("a proxy");
            assert_eq!(outside.as_str(), "http://proxy.example:8080/");
            assert_eq!(proxy("https://inside.example"), None);
        });
        assert!(script_runner("no address").is_none());
        let missing = script_runner("file:///no-such.pac").expect("an address");
        assert_eq!(missing("https://a.example"), None);
    }
}
