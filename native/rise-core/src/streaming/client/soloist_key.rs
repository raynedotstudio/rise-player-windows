//! Gets the listener's own Soloist key from Spotify's page for it, which the shell opens unseen in
//! the browser that they signed in to Spotify with. The shell shows what Spotify asks for in its
//! own way: the page is only looked at, and its own buttons are pressed once the listener agrees.
//! Anything that is not known here is left to the page itself, which is then shown.

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::net::Request;
use super::soloist::is_key;
use super::Client;

const PAGE: &str = "https://developer.spotify.com/dashboard/soloist";
const PAGE_HOST: &str = "developer.spotify.com";
const TERMS_PLACE: &str = "https://www.spotify.com/";
const MOST_TERMS_BYTES: usize = 2 * 1024 * 1024;
/// A shorter text than this is an error page, or the terms have moved.
const FEWEST_BLOCKS: usize = 10;
/// Somebody who is signed in only passes through the sign-in page.
const PASSING_MS: f64 = 3_000.0;
const SETTLED_MS: f64 = 1_500.0;
const PATIENCE_MS: f64 = 20_000.0;

/// Remembers what the page's own requests are answered with. It runs before the page does.
const WATCH: &str = r#"(() => {
  if (location.origin !== 'https://developer.spotify.com' || window.riseKey) return;
  const seen = window.riseKey = { since: 0 };
  const names = { '/api/wristband/v1/consent': 'consent', '/api/wristband/v1/key': 'key' };
  const real = window.fetch;
  window.fetch = async function (...args) {
    const answer = await real.apply(this, args);
    try {
      const url = new URL(typeof args[0] === 'string' ? args[0] : args[0].url ?? args[0], location);
      const name = names[url.pathname];
      const isChange = (args[1]?.method ?? 'GET') !== 'GET';
      if (name === 'key' || (name && !isChange))
        answer.clone().json().catch(() => ({})).then(value => {
          seen[name] = { status: answer.status, isChange, value };
        });
      else if (name && answer.ok && seen.consent) {
        seen.consent.value.accepted = true;
        seen.since = performance.now();
        seen.isDone = true;
      }
    } catch { }
    return answer;
  };
})()"#;

const LOOK: &str = r#"(() => {
  const seen = window.riseKey ?? {};
  const box = document.getElementById('accepted');
  const link = document.querySelector('[role=dialog] a[href*="/legal/"]');
  const section = document.querySelector('section[aria-labelledby=soloist-key-heading]');
  const buttons = section ? section.querySelectorAll('button') : [];
  return {
    host: location.host,
    waited: performance.now() - (seen.since ?? 0),
    isBusy: !!seen.since && !seen.isDone && performance.now() - seen.since < 10000,
    developerTerms: box ? box.closest('form')?.querySelector('[role=region]')?.innerHTML ?? '' : null,
    spotifyTerms: document.getElementById('soloist-terms-accepted') ? link?.href ?? '' : null,
    isTwoStep: !!document.querySelector('a[href*="twostepauth"]'),
    canMake: buttons.length === 1 && !buttons[0].disabled && !section.querySelector('code'),
    consent: seen.consent ?? null,
    key: seen.key ?? null,
  };
})()"#;

/// Ticks the box and presses the button next to it, which only works a moment later.
fn accept(id: &str) -> String {
    format!(
        r"(() => {{
  const box = document.getElementById('{id}');
  if (!box || !window.riseKey) return;
  window.riseKey.since = performance.now();
  window.riseKey.isDone = false;
  if (!box.checked) box.click();
  const place = box.closest('form') ?? box.closest('[role=dialog]');
  let tries = 0;
  const wait = setInterval(() => {{
    const button = [...place.querySelectorAll('button')].find(b => !b.disabled && /^accept/i.test(b.textContent.trim()));
    if (button) button.click();
    if (button || ++tries > 60) clearInterval(wait);
  }}, 50);
}})()"
    )
}

/// It is pressed once: with a key there already, the same request would replace that one.
const MAKE: &str = r"(() => {
  const seen = window.riseKey;
  const button = document.querySelector('section[aria-labelledby=soloist-key-heading] button');
  if (!seen || seen.isMade || !button) return;
  seen.isMade = true;
  seen.isDone = false;
  seen.since = performance.now();
  button.click();
})()";

/// The page does not ask for the key by itself once the terms are accepted.
const LOAD_AGAIN: &str = r"(() => {
  if (sessionStorage.riseLoaded) return;
  sessionStorage.riseLoaded = '1';
  location.reload();
})()";

/// The page to open, a script to run before it does anything, and one that looks at it.
#[derive(Debug, Clone, Serialize)]
pub struct KeyPage {
    pub url: &'static str,
    pub script: &'static str,
    pub look: &'static str,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum KeyStage {
    #[default]
    Loading,
    /// The listener has to do something on the page itself.
    Page,
    /// `action` accepts these terms, once the listener does.
    DeveloperTerms,
    SpotifyTerms,
    /// `action` is for right now.
    Working,
    NeedsPremium,
    Ready,
}

#[derive(Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct KeyStep {
    pub stage: KeyStage,
    pub terms: Vec<TermsBlock>,
    /// The script to run on the page.
    pub action: String,
    pub key: String,
}

impl std::fmt::Debug for KeyStep {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "KeyStep({:?}, {} blocks)", self.stage, self.terms.len())
    }
}

/// A paragraph of the terms.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TermsBlock {
    /// 1 for the title and more for smaller headings, or 0 for a text.
    pub heading: u8,
    /// What the links to a heading have after their `#`.
    pub id: String,
    /// How many lists it is in.
    pub indent: usize,
    /// Its number or letter in the list, or a dot.
    pub marker: String,
    pub parts: Vec<TermsPart>,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TermsPart {
    pub text: String,
    pub is_bold: bool,
    pub link: Option<String>,
}

#[derive(Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct Look {
    host: String,
    waited: f64,
    is_busy: bool,
    developer_terms: Option<String>,
    spotify_terms: Option<String>,
    is_two_step: bool,
    can_make: bool,
    consent: Option<Answered>,
    key: Option<Answered>,
}

#[derive(Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct Answered {
    status: u16,
    is_change: bool,
    value: Value,
}

impl From<KeyStage> for KeyStep {
    fn from(stage: KeyStage) -> Self {
        Self {
            stage,
            ..Self::default()
        }
    }
}

/// What to do next, apart from the terms, whose text may have to be fetched.
fn next(look: &Look) -> KeyStep {
    let after = |ms: f64| {
        KeyStep::from(if look.waited > ms {
            KeyStage::Page
        } else {
            KeyStage::Loading
        })
    };
    if look.host != PAGE_HOST {
        return after(PASSING_MS);
    }
    if look.is_two_step {
        return KeyStage::Page.into();
    }
    if let Some(key) = &look.key {
        if let Some(found) = key.value["key"]["keyValue"].as_str() {
            if (200..300).contains(&key.status) && is_key(found) {
                return KeyStep {
                    key: found.to_owned(),
                    ..KeyStage::Ready.into()
                };
            }
        }
    }
    let Some(consent) = look.consent.as_ref().filter(|c| c.status == 200) else {
        return after(PATIENCE_MS);
    };
    if consent.value["accepted"] == true && consent.value["isPremium"] != true {
        return KeyStage::NeedsPremium.into();
    }
    match &look.key {
        // Why it was not made is on the page.
        Some(key) if key.is_change => KeyStage::Page.into(),
        // After any other error there could be a key, which a new one would replace.
        Some(key) if !matches!(key.status, 200..=299 | 404) => KeyStage::Page.into(),
        _ if look.is_busy => KeyStage::Loading.into(),
        Some(_) if look.can_make => KeyStep {
            action: MAKE.to_owned(),
            ..KeyStage::Working.into()
        },
        None if look.can_make && (SETTLED_MS..PATIENCE_MS).contains(&look.waited) => KeyStep {
            action: LOAD_AGAIN.to_owned(),
            ..KeyStage::Working.into()
        },
        _ => after(PATIENCE_MS),
    }
}

impl Client {
    pub fn soloist_key_page(&self) -> KeyPage {
        KeyPage {
            url: PAGE,
            script: WATCH,
            look: LOOK,
        }
    }

    /// `look` is what the script of that name gave.
    pub async fn look_at_soloist_key(&self, look: &str) -> KeyStep {
        let look: Look = serde_json::from_str(look).unwrap_or_default();
        let (stage, terms, id) = if let Some(html) = &look.developer_terms {
            if look.is_busy {
                return KeyStage::Loading.into();
            }
            (KeyStage::DeveloperTerms, blocks(html, PAGE), "accepted")
        } else if let Some(address) = &look.spotify_terms {
            if look.is_busy {
                return KeyStage::Loading.into();
            }
            let terms = self.spotify_terms(address).await;
            (KeyStage::SpotifyTerms, terms, "soloist-terms-accepted")
        } else {
            return next(&look);
        };
        // Nobody should accept what they cannot read.
        if terms.len() < FEWEST_BLOCKS {
            return KeyStage::Page.into();
        }
        KeyStep {
            terms,
            action: accept(id),
            ..stage.into()
        }
    }

    async fn spotify_terms(&self, address: &str) -> Vec<TermsBlock> {
        if !address.starts_with(TERMS_PLACE) {
            return Vec::new();
        }
        let request = Request::get(address).at_most(MOST_TERMS_BYTES);
        let page = self.net.send(&request).await;
        if !page.is_ok() {
            self.net.log(format!(
                "Spotify's terms could not be read: {}",
                page.status
            ));
            return Vec::new();
        }
        let html = String::from_utf8_lossy(&page.body);
        // The links around the terms are not part of them.
        let main = html.find("<main").map_or("", |start| &html[start..]);
        let main = main.split("</main>").next().unwrap_or_default();
        let text = main.find("<h1").map_or("", |start| &main[start..]);
        blocks(text, address)
    }
}

struct List {
    is_ordered: bool,
    count: usize,
}

fn roman(mut number: usize) -> String {
    let mut text = String::new();
    for (value, sign) in [
        (100, "c"),
        (90, "xc"),
        (50, "l"),
        (40, "xl"),
        (10, "x"),
        (9, "ix"),
        (5, "v"),
        (4, "iv"),
        (1, "i"),
    ] {
        while number >= value {
            text.push_str(sign);
            number -= value;
        }
    }
    text
}

/// Spotify numbers the lists in its terms this way.
fn marker(list: &List, depth: usize) -> String {
    if !list.is_ordered {
        return "•".to_owned();
    }
    match (depth, u8::try_from(list.count)) {
        (2, Ok(count @ 1..=26)) => format!("{}.", char::from(b'a' + count - 1)),
        (3.., _) => format!("{}.", roman(list.count)),
        _ => format!("{}.", list.count),
    }
}

fn plain(text: &str) -> String {
    let mut plain = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(start) = rest.find('&') {
        plain.push_str(&rest[..start]);
        rest = &rest[start..];
        let end = rest.find(';').filter(|end| *end <= 9);
        let name = end.map_or("", |end| &rest[1..end]);
        let code = name
            .strip_prefix('#')
            .and_then(|code| match code.strip_prefix(['x', 'X']) {
                Some(code) => u32::from_str_radix(code, 16).ok(),
                None => code.parse().ok(),
            });
        let sign = match name {
            "amp" => Some('&'),
            "lt" => Some('<'),
            "gt" => Some('>'),
            "quot" => Some('"'),
            "apos" => Some('\''),
            "nbsp" => Some(' '),
            "lsquo" => Some('‘'),
            "rsquo" => Some('’'),
            "ldquo" => Some('“'),
            "rdquo" => Some('”'),
            "ndash" => Some('–'),
            "mdash" => Some('—'),
            "hellip" => Some('…'),
            _ => code.and_then(char::from_u32),
        };
        if let (Some(sign), Some(end)) = (sign, end) {
            plain.push(sign);
            rest = &rest[end + 1..];
        } else {
            plain.push('&');
            rest = &rest[1..];
        }
    }
    plain + rest
}

/// The value of an attribute, from what is between the brackets of a tag.
fn attribute<'a>(tag: &'a str, name: &str) -> Option<&'a str> {
    let start = tag.find(&format!(" {name}=\""))? + name.len() + 3;
    tag[start..].split('"').next()
}

#[derive(Default)]
struct Reader {
    blocks: Vec<TermsBlock>,
    block: TermsBlock,
    lists: Vec<List>,
    marker: String,
    bold: usize,
    link: Option<String>,
}

impl Reader {
    fn text(&mut self, text: &str) {
        let text = plain(text);
        let mut words = text.split_whitespace().collect::<Vec<_>>().join(" ");
        let ends_open = |part: &TermsPart| part.text.ends_with(' ');
        if text.starts_with(char::is_whitespace)
            && self.block.parts.last().is_some_and(|part| !ends_open(part))
        {
            words.insert(0, ' ');
        }
        if text.ends_with(char::is_whitespace) && !words.is_empty() && !words.ends_with(' ') {
            words.push(' ');
        }
        if words.is_empty() {
            return;
        }
        let part = TermsPart {
            text: words,
            is_bold: self.bold > 0,
            link: self.link.clone(),
        };
        match self.block.parts.last_mut() {
            Some(last) if last.is_bold == part.is_bold && last.link == part.link => {
                last.text.push_str(&part.text);
            }
            _ => self.block.parts.push(part),
        }
    }

    fn end_block(&mut self) {
        let mut block = std::mem::take(&mut self.block);
        if block.parts.iter().all(|part| part.text.trim().is_empty()) {
            // The same heading goes on.
            (self.block.heading, self.block.id) = (block.heading, block.id);
            return;
        }
        if let Some(last) = block.parts.last_mut() {
            last.text.truncate(last.text.trim_end().len());
        }
        block.indent = self.lists.len();
        block.marker = std::mem::take(&mut self.marker);
        self.blocks.push(block);
    }

    fn tag(&mut self, tag: &str, base: Option<&url::Url>) {
        let is_end = tag.starts_with('/');
        let name = tag.trim_start_matches('/');
        let name = name
            .split(|c: char| c.is_whitespace() || c == '/')
            .next()
            .unwrap_or_default();
        match name {
            "strong" | "b" if is_end => self.bold = self.bold.saturating_sub(1),
            "strong" | "b" => self.bold += 1,
            "a" if is_end => self.link = None,
            "a" => {
                let link = attribute(tag, "href").map(plain);
                let link = link.and_then(|link| match base {
                    Some(base) => base.join(&link).ok(),
                    None => None,
                });
                self.link = link
                    .filter(|link| matches!(link.scheme(), "http" | "https"))
                    .map(Into::into);
            }
            "ol" | "ul" => {
                self.end_block();
                if is_end {
                    self.lists.pop();
                } else {
                    let first = attribute(tag, "start").and_then(|start| start.parse().ok());
                    self.lists.push(List {
                        is_ordered: name == "ol",
                        count: first.unwrap_or(1_usize).saturating_sub(1),
                    });
                }
            }
            "li" => {
                self.end_block();
                let depth = self.lists.len();
                if let Some(list) = self.lists.last_mut().filter(|_| !is_end) {
                    list.count += 1;
                    self.marker = marker(list, depth);
                }
            }
            "h1" | "h2" | "h3" | "h4" | "h5" | "h6" => {
                self.end_block();
                self.block.heading = 0;
                self.block.id.clear();
                if !is_end {
                    self.block.heading = name.as_bytes()[1] - b'0';
                    self.block.id = attribute(tag, "id").unwrap_or_default().to_owned();
                }
            }
            "p" | "div" | "br" | "section" | "tr" => self.end_block(),
            "td" | "th" => self.text(" "),
            _ => {}
        }
    }
}

/// The text of a page, as paragraphs for the shell to show its own way.
fn blocks(html: &str, address: &str) -> Vec<TermsBlock> {
    let base = url::Url::parse(address).ok();
    let mut reader = Reader::default();
    let mut rest = html;
    while !rest.is_empty() {
        let (text, after) = rest.split_once('<').unwrap_or((rest, ""));
        reader.text(text);
        if after.is_empty() {
            break;
        }
        let hidden = ["script", "style", "svg", "!--"]
            .into_iter()
            .find(|name| after.starts_with(name));
        rest = match hidden {
            Some("!--") => after.split_once("-->").map_or("", |(_, rest)| rest),
            Some(name) => after
                .split_once(&format!("</{name}>"))
                .map_or("", |(_, rest)| rest),
            None => {
                let (tag, rest) = after.split_once('>').unwrap_or((after, ""));
                reader.tag(tag, base.as_ref());
                rest
            }
        };
    }
    reader.end_block();
    reader.blocks
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::*;

    fn step(look: Value) -> KeyStep {
        next(&serde_json::from_value(look).expect("a look"))
    }

    #[allow(clippy::needless_pass_by_value)] // The cases read better without borrows.
    fn with(consent: Value, key: Value) -> Value {
        json!({ "host": PAGE_HOST, "waited": 900.0, "canMake": true,
            "consent": { "status": 200, "value": consent }, "key": key })
    }

    #[test]
    fn the_page_is_only_shown_when_the_listener_has_to_do_something_there() {
        let stage = |look| step(look).stage;
        let sign_in = |waited: f64| json!({ "host": "accounts.spotify.com", "waited": waited });
        assert_eq!(stage(sign_in(500.0)), KeyStage::Loading);
        assert_eq!(stage(sign_in(5_000.0)), KeyStage::Page);
        let page = |waited: f64| json!({ "host": PAGE_HOST, "waited": waited });
        assert_eq!(stage(page(5_000.0)), KeyStage::Loading);
        assert_eq!(stage(page(25_000.0)), KeyStage::Page);
        assert_eq!(
            stage(json!({ "host": PAGE_HOST, "isTwoStep": true })),
            KeyStage::Page
        );
        assert_eq!(stage(json!({})), KeyStage::Loading);
    }

    #[test]
    fn a_key_is_only_made_when_there_is_none() {
        let agreed = json!({ "accepted": true, "isPremium": true });
        let there = json!({ "status": 200, "value": { "key": { "keyValue": "abc" } } });
        let found = step(with(agreed.clone(), there));
        assert_eq!((found.stage, found.key.as_str()), (KeyStage::Ready, "abc"));
        assert!(!format!("{found:?}").contains("abc"));
        for none in [
            json!({ "status": 404 }),
            json!({ "status": 200, "value": {} }),
        ] {
            assert_eq!(step(with(agreed.clone(), none)).stage, KeyStage::Working);
        }
        // Nor is one made before it is known whether there is one.
        let mut accepted = with(agreed.clone(), Value::Null);
        assert_eq!(step(accepted.clone()).stage, KeyStage::Loading);
        accepted["waited"] = json!(2_000.0);
        assert_eq!(step(accepted).action, LOAD_AGAIN);
        // There may be one.
        let broken = step(with(agreed.clone(), json!({ "status": 503 })));
        assert_eq!(broken.stage, KeyStage::Page);
        let refused = json!({ "status": 403, "isChange": true });
        assert_eq!(step(with(agreed.clone(), refused)).stage, KeyStage::Page);
        // It is being made.
        let mut busy = with(agreed, json!({ "status": 404 }));
        busy["isBusy"] = json!(true);
        assert_eq!(step(busy).stage, KeyStage::Loading);
        let free = json!({ "accepted": true, "isPremium": false });
        let free = step(with(free, json!({ "status": 404 })));
        assert_eq!(free.stage, KeyStage::NeedsPremium);
    }

    #[test]
    fn terms_become_paragraphs() {
        let html = r#"<h2 class="x" id="use"><strong>1. Use &amp; abuse</strong></h2><style>p{}</style>
            <div> By <b>signing up</b>, see
            the <a href="/legal/privacy">Policy</a>. </div><br>
            <ol start="3"><li>Three<ol><li><p>Inner</p></li></ol></li><li>Four</li></ol><ul><li>Dot</li></ul>"#;
        let found = blocks(html, "https://www.spotify.com/uk/legal/end/");
        let text = |block: &TermsBlock| {
            let parts = block.parts.iter().map(|part| part.text.as_str());
            (
                block.heading,
                block.indent,
                block.marker.clone(),
                parts.collect::<String>(),
            )
        };
        let texts: Vec<_> = found.iter().map(text).collect();
        let line = |heading, indent, marker: &str, text: &str| {
            (heading, indent, marker.to_owned(), text.to_owned())
        };
        assert_eq!(
            texts,
            [
                line(2, 0, "", "1. Use & abuse"),
                line(0, 0, "", "By signing up, see the Policy."),
                line(0, 1, "3.", "Three"),
                line(0, 2, "a.", "Inner"),
                line(0, 1, "4.", "Four"),
                line(0, 1, "•", "Dot"),
            ]
        );
        let link = found[1].parts.iter().find_map(|part| part.link.as_deref());
        assert_eq!(link, Some("https://www.spotify.com/legal/privacy"));
        assert!(found[1].parts[1].is_bold);
        assert_eq!((found[0].id.as_str(), found[1].id.as_str()), ("use", ""));
    }
}
