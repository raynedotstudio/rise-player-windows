//! What the listener can change about each visualiser, in percent, and what they did change. Only
//! what differs from usual is kept, as one JSON object with a member for each visualiser.

use std::path::Path;

use serde::Serialize;
use serde_json::{Map, Value};

/// The preset that is a program of its own, and not a file in the folder of presets.
pub const MAGNETOSPHERE: &str = "Magnetosphere";
/// How many styles that one has. They have no names.
pub const STYLES: u32 = 20;
const STYLE: &str = "style";

/// Something that can be changed. The name is that of a member of `Tweaks` in `rise-visual`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Tweak {
    pub key: &'static str,
    pub least: i64,
    pub most: i64,
    pub step: i64,
    pub usual: i64,
}

const fn tweak(key: &'static str, least: i64, most: i64, step: i64, usual: i64) -> Tweak {
    Tweak {
        key,
        least,
        most,
        step,
        usual,
    }
}

const SENSITIVITY: Tweak = tweak("sensitivity", 25, 200, 5, 100);
const SPEED: Tweak = tweak("speed", 25, 200, 5, 100);
const BRIGHTNESS: Tweak = tweak("brightness", 20, 100, 5, 100);

/// What can be changed about a visualiser, which depends on what draws it.
pub fn of(id: &str) -> Vec<Tweak> {
    match id {
        MAGNETOSPHERE => return vec![SENSITIVITY, BRIGHTNESS],
        // Pictures and videos, which are shown as they are.
        "ArtistImages" | "SpotifyCanvas" => return Vec::new(),
        _ => {}
    }
    let mut tweaks = vec![SENSITIVITY, SPEED, BRIGHTNESS];
    let kind = Path::new(id).extension().and_then(|kind| kind.to_str());
    match kind.map(str::to_ascii_lowercase).as_deref() {
        Some("milk") => tweaks.extend([
            tweak("zoom", -100, 100, 5, 0),
            tweak("turn", -100, 100, 5, 0),
            tweak("warp", 0, 300, 10, 100),
        ]),
        Some("avs") => tweaks.push(tweak("detail", 50, 200, 25, 100)),
        _ => {}
    }
    tweaks
}

/// What was changed, as the settings keep it. Text that cannot be read has nothing.
#[derive(Debug, Clone, Default)]
pub struct Changed(Map<String, Value>);

impl Changed {
    pub fn read(kept: &str) -> Self {
        Self(serde_json::from_str(kept).unwrap_or_default())
    }

    /// Empty when nothing is changed.
    pub fn text(&self) -> String {
        if self.0.is_empty() {
            return String::new();
        }
        Value::Object(self.0.clone()).to_string()
    }

    /// What was changed about one, to be sent to it.
    pub fn of(&self, id: &str) -> Map<String, Value> {
        let changed = self.0.get(id).and_then(Value::as_object);
        changed.cloned().unwrap_or_default()
    }

    /// What everything about one is set to.
    pub fn values(&self, id: &str) -> Map<String, Value> {
        let changed = self.of(id);
        let value = |tweak: Tweak| {
            let own = changed.get(tweak.key).and_then(Value::as_i64);
            let value = own.map_or(tweak.usual, |own| own.clamp(tweak.least, tweak.most));
            (tweak.key.to_owned(), value.into())
        };
        of(id).into_iter().map(value).collect()
    }

    /// Which of its styles Magnetosphere is to stay with. `None` is another with each song.
    pub fn style(&self) -> Option<u32> {
        let style = self.of(MAGNETOSPHERE).get(STYLE)?.as_u64()?;
        u32::try_from(style).ok().filter(|style| *style < STYLES)
    }

    /// Changes one thing about one visualiser. `None`, or what it usually is, forgets it.
    pub fn set(&mut self, id: &str, key: &str, value: Option<i64>) {
        let usual = of(id).into_iter().find(|tweak| tweak.key == key);
        let value = value.filter(|value| usual.map_or(true, |tweak| tweak.usual != *value));
        let mut changed = self.of(id);
        match value {
            Some(value) => drop(changed.insert(key.to_owned(), value.into())),
            None => drop(changed.remove(key)),
        }
        if changed.is_empty() {
            self.0.remove(id);
        } else {
            self.0.insert(id.to_owned(), changed.into());
        }
    }

    pub fn reset(&mut self, id: &str) {
        self.0.remove(id);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_what_differs_is_kept() {
        let mut changed = Changed::read("not json");
        changed.set("a.milk", "zoom", Some(20));
        changed.set("a.milk", "speed", Some(100));
        assert_eq!(changed.text(), r#"{"a.milk":{"zoom":20}}"#);
        assert_eq!(changed.values("a.milk")["zoom"], 20);
        assert_eq!(changed.values("a.milk")["warp"], 100);
        changed.set("a.milk", "zoom", Some(0));
        assert_eq!(changed.text(), "");
    }

    #[test]
    fn a_value_stays_in_its_range() {
        let changed = Changed::read(r#"{"Bars":{"speed":9000,"sensitivity":"loud"}}"#);
        assert_eq!(changed.values("Bars")["speed"], 200);
        assert_eq!(changed.values("Bars")["sensitivity"], 100);
    }

    #[test]
    fn magnetosphere_keeps_a_style() {
        let mut changed = Changed::default();
        changed.set(MAGNETOSPHERE, STYLE, Some(0));
        assert_eq!(changed.style(), Some(0));
        changed.set(MAGNETOSPHERE, STYLE, None);
        assert_eq!((changed.style(), changed.text().as_str()), (None, ""));
        assert_eq!(
            Changed::read(r#"{"Magnetosphere":{"style":99}}"#).style(),
            None
        );
    }

    #[test]
    fn what_can_be_changed_depends_on_what_draws_it() {
        assert_eq!(of("A.MILK").len(), 6);
        assert_eq!(of("a.avs").last().map(|t| t.key), Some("detail"));
        assert_eq!(of(MAGNETOSPHERE).len(), 2);
        assert!(of("SpotifyCanvas").is_empty());
    }
}
