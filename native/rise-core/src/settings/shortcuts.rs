//! The player's keyboard shortcuts: what can have one, the keys each has by default, and the keys
//! the listener gave them instead.
//!
//! Keys are written as text, such as `Ctrl+Shift+E`, with names that are the same everywhere. A
//! shell turns its own key codes into these names.

use std::collections::HashSet;
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::spec::{SHORTCUTS, SHORTCUT_PRESET};
use super::Store;
use crate::error::{CoreError, CoreResult};
use crate::tasks::lock;

/// The id of an action, the group it is shown in and its usual keys. The settings hold the ids, so
/// they must not change.
type Action = (&'static str, &'static str, &'static [&'static str]);

static ACTIONS: &[Action] = &[
    ("playPause", "playback", &["Space", "K", "P", "Ctrl+P"]),
    ("previous", "playback", &["Shift+P"]),
    ("next", "playback", &["Shift+N"]),
    ("skipBack", "playback", &["Left", "J"]),
    ("skipForward", "playback", &["Right", "L"]),
    ("previousChapter", "playback", &[]),
    ("nextChapter", "playback", &[]),
    ("shuffle", "playback", &["Ctrl+S"]),
    ("repeat", "playback", &["Ctrl+R"]),
    ("slower", "playback", &[]),
    ("faster", "playback", &[]),
    ("volumeUp", "sound", &["Up"]),
    ("volumeDown", "sound", &["Down"]),
    ("mute", "sound", &["M"]),
    ("equaliser", "sound", &["Ctrl+Shift+E"]),
    ("snapshot", "video", &["S", "Shift+S"]),
    ("zoom", "video", &["Ctrl+Shift+Z"]),
    ("rotate", "video", &["Ctrl+Shift+R"]),
    ("lookLeft", "video", &["Shift+Left", "NumPad4"]),
    ("lookRight", "video", &["Shift+Right", "NumPad6"]),
    ("lookUp", "video", &["Shift+Up", "NumPad8"]),
    ("lookDown", "video", &["Shift+Down", "NumPad2"]),
    ("lookCloser", "video", &["Plus", "Add"]),
    ("lookWider", "video", &["Minus", "Subtract"]),
    ("resetView", "video", &["R", "NumPad5"]),
    ("fullScreen", "view", &["F", "F11"]),
    ("compactOverlay", "view", &["Ctrl+M"]),
    ("queue", "view", &["Q", "Ctrl+Q"]),
    ("lyrics", "view", &[]),
    ("cast", "view", &["Ctrl+K"]),
    ("openFiles", "view", &["Ctrl+O"]),
    ("openFolder", "view", &[]),
];

const MODIFIERS: [&str; 3] = ["Ctrl", "Alt", "Shift"];

/// The keys with a name of their own. Letters, digits, `F1` to `F24`, `NumPad0` to `NumPad9` and
/// `Oem1` to `Oem8` can be used too. Escape, Tab and Enter cannot: they get about the app itself.
const NAMED_KEYS: &[&str] = &[
    "Space",
    "Left",
    "Right",
    "Up",
    "Down",
    "Home",
    "End",
    "PageUp",
    "PageDown",
    "Insert",
    "Delete",
    "Backspace",
    "Add",
    "Subtract",
    "Multiply",
    "Divide",
    "Decimal",
    "Plus",
    "Minus",
    "Comma",
    "Period",
    "Oem102",
];

/// What the system does with these comes before any app.
const RESERVED: [&str; 2] = ["Alt+F4", "Alt+Space"];

/// Something that can be done with a key, and the keys that do it now.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Shortcut {
    pub id: &'static str,
    pub group: &'static str,
    pub keys: Vec<String>,
    /// The keys are not the usual ones.
    pub is_changed: bool,
}

/// What stands in the way of giving a key to an action.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct KeyUse {
    pub is_usable: bool,
    /// The action that has it now.
    pub owner: Option<&'static str>,
}

/// The key of a menu item that an extension added.
#[derive(Debug, Clone, Default, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct ExtensionKey {
    pub key: String,
    pub ctrl: bool,
    pub shift: bool,
}

/// Which of the extensions' keys was pressed. They come before the player's own, and have no Alt.
pub fn extension_with(pressed: &str, keys: &[Option<ExtensionKey>]) -> Option<usize> {
    let mut held: Vec<&str> = pressed.split('+').collect();
    let pressed = held.pop()?;
    let is_it = |own: &ExtensionKey| {
        held.contains(&"Ctrl") == own.ctrl
            && held.contains(&"Shift") == own.shift
            && !held.contains(&"Alt")
            && plain_name(&own.key).eq_ignore_ascii_case(pressed)
    };
    keys.iter().position(|own| own.as_ref().is_some_and(is_it))
}

/// Extensions can also use the names Windows has for keys.
fn plain_name(key: &str) -> String {
    let key = key.trim();
    let lower = key.to_ascii_lowercase();
    let digit = |prefix: &str| lower.strip_prefix(prefix).filter(|rest| rest.len() == 1);
    if let Some(digit) = digit("numberpad") {
        format!("NumPad{digit}")
    } else if let Some(digit) = digit("number") {
        digit.to_owned()
    } else if lower == "back" {
        "Backspace".to_owned()
    } else {
        key.to_owned()
    }
}

fn is_key(name: &str) -> bool {
    let numbered = |prefix: &str, first: u8, last: u8| {
        let number = name.strip_prefix(prefix);
        number.is_some_and(|text| (first..=last).any(|n| n.to_string() == text))
    };
    let is_letter = name.len() == 1 && name.bytes().all(|b| b.is_ascii_uppercase());
    is_letter
        || numbered("", 0, 9)
        || numbered("F", 1, 24)
        || numbered("NumPad", 0, 9)
        || numbered("Oem", 1, 8)
        || NAMED_KEYS.contains(&name)
}

/// The one way to write a key with its modifiers, or `None` when it cannot be a shortcut.
fn canonical(text: &str) -> Option<String> {
    let mut parts: Vec<&str> = text.split('+').collect();
    let key = parts.pop().filter(|key| is_key(key))?;
    if parts.iter().any(|part| !MODIFIERS.contains(part)) {
        return None;
    }
    let held = MODIFIERS.into_iter().filter(|m| parts.contains(m));
    let written = held.chain([key]).collect::<Vec<_>>().join("+");
    (!RESERVED.contains(&written.as_str())).then_some(written)
}

fn usual() -> Vec<Shortcut> {
    let shortcut = |(id, group, keys): &Action| Shortcut {
        id,
        group,
        keys: keys.iter().map(|key| (*key).to_owned()).collect(),
        is_changed: false,
    };
    ACTIONS.iter().map(shortcut).collect()
}

/// Reads the listener's own shortcuts. The settings have a line for each action that was changed:
/// its id and its keys, with tabs between them. A key does one thing only; the listener's choice
/// comes before the usual one.
fn parse(text: &str) -> Vec<Shortcut> {
    let mut all = usual();
    let mut taken = HashSet::new();
    for line in text.lines() {
        let mut fields = line.split('\t');
        let id = fields.next().unwrap_or("");
        let Some(own) = all.iter_mut().find(|own| own.id == id && !own.is_changed) else {
            continue;
        };
        own.keys = fields
            .filter_map(canonical)
            .filter(|key| taken.insert(key.clone()))
            .collect();
        own.is_changed = true;
    }
    for own in all.iter_mut().filter(|own| !own.is_changed) {
        let before = own.keys.len();
        own.keys.retain(|key| !taken.contains(key));
        own.is_changed = own.keys.len() != before;
    }
    all
}

fn format(all: &[Shortcut]) -> String {
    let mut lines = Vec::new();
    for (own, usual) in all.iter().zip(usual()) {
        if own.keys != usual.keys {
            let keys = own.keys.iter().map(String::as_str);
            lines.push(
                [own.id]
                    .into_iter()
                    .chain(keys)
                    .collect::<Vec<_>>()
                    .join("\t"),
            );
        }
    }
    lines.join("\n")
}

fn read(settings: &Store) -> Vec<Shortcut> {
    if settings.get(SHORTCUT_PRESET) == "Custom" {
        parse(settings.get(SHORTCUTS).as_str().unwrap_or(""))
    } else {
        usual()
    }
}

/// The shortcuts the settings hold.
#[derive(Debug)]
pub struct Shortcuts<'a>(&'a Mutex<Store>);

impl<'a> Shortcuts<'a> {
    pub fn new(settings: &'a Mutex<Store>) -> Self {
        Self(settings)
    }

    /// Everything that can have a key, in the order it is shown.
    pub fn all(&self) -> Vec<Shortcut> {
        read(&lock(self.0))
    }

    pub fn use_of(&self, key: &str) -> KeyUse {
        let key = canonical(key);
        let owner = key.as_ref().and_then(|key| {
            let all = self.all();
            all.iter()
                .find(|own| own.keys.contains(key))
                .map(|own| own.id)
        });
        KeyUse {
            is_usable: key.is_some(),
            owner,
        }
    }

    /// Changes the keys of one action. Any change makes the shortcuts the listener's own, starting
    /// from the ones in use.
    fn change(&self, id: &str, edit: impl FnOnce(&mut Vec<String>)) -> CoreResult<()> {
        let mut settings = lock(self.0);
        let mut all = read(&settings);
        let unknown = || CoreError::Refused(format!("Nothing is called `{id}`."));
        let place = all
            .iter()
            .position(|own| own.id == id)
            .ok_or_else(unknown)?;
        edit(&mut all[place].keys);
        let given = all[place].keys.clone();
        for (_, other) in all.iter_mut().enumerate().filter(|(i, _)| *i != place) {
            other.keys.retain(|key| !given.contains(key));
        }
        let before = [SHORTCUT_PRESET, SHORTCUTS].map(|key| settings.get(key));
        settings.set(SHORTCUTS, &Value::from(format(&all)))?;
        settings.set(SHORTCUT_PRESET, &Value::from("Custom"))?;
        settings.shortcuts_before = Some(before);
        Ok(())
    }

    /// Takes back the last change. That also brings back the listener's own keys which a change to the
    /// default ones replaced.
    pub fn undo(&self) -> CoreResult<()> {
        let mut settings = lock(self.0);
        if let Some([preset, own]) = settings.shortcuts_before.take() {
            settings.set(SHORTCUTS, &own)?;
            settings.set(SHORTCUT_PRESET, &preset)?;
        }
        Ok(())
    }

    /// Whether the listener's own keys are used, and not the default ones.
    pub fn is_custom(&self) -> bool {
        lock(self.0).get(SHORTCUT_PRESET) == "Custom"
    }

    pub fn use_custom(&self, is_custom: bool) -> CoreResult<()> {
        if is_custom == self.is_custom() {
            return Ok(());
        }
        let mut settings = lock(self.0);
        settings.shortcuts_before = None;
        let preset = if is_custom { "Custom" } else { "Default" };
        settings.set(SHORTCUT_PRESET, &Value::from(preset))
    }

    /// Goes back to the default keys, and forgets the listener's own.
    pub fn reset_all(&self) -> CoreResult<()> {
        let mut settings = lock(self.0);
        settings.shortcuts_before = None;
        settings.remove(SHORTCUT_PRESET)?;
        settings.remove(SHORTCUTS)
    }

    /// Gives an action a key, in the place of `instead_of` when it has that one. The action that
    /// had the key loses it.
    pub fn give(&self, id: &str, key: &str, instead_of: Option<&str>) -> CoreResult<()> {
        let unusable = || CoreError::Refused(format!("`{key}` cannot be a shortcut."));
        let key = canonical(key).ok_or_else(unusable)?;
        self.change(id, |keys| {
            if instead_of != Some(&key) {
                keys.retain(|own| *own != key);
            }
            match keys.iter_mut().find(|own| Some(own.as_str()) == instead_of) {
                Some(own) => *own = key,
                None => keys.push(key),
            }
        })
    }

    pub fn take(&self, id: &str, key: &str) -> CoreResult<()> {
        self.change(id, |keys| keys.retain(|own| own != key))
    }

    /// Gives an action its usual keys, also those that another has now.
    pub fn reset(&self, id: &str) -> CoreResult<()> {
        let usual = usual().into_iter().find(|own| own.id == id);
        self.change(id, |keys| {
            *keys = usual.map_or_else(Vec::new, |own| own.keys);
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_usual_keys_are_usable_and_do_one_thing_each() {
        let mut seen = HashSet::new();
        for own in usual() {
            for key in own.keys {
                assert_eq!(canonical(&key).as_ref(), Some(&key));
                assert!(seen.insert(key.clone()), "{key}");
            }
        }
    }

    #[test]
    fn a_key_is_written_one_way() {
        assert_eq!(canonical("Shift+Ctrl+E").as_deref(), Some("Ctrl+Shift+E"));
        assert_eq!(canonical("Alt+F12").as_deref(), Some("Alt+F12"));
        assert_eq!(canonical("NumPad7").as_deref(), Some("NumPad7"));
        for text in [
            "", "Ctrl", "Ctrl+", "Escape", "Tab", "e", "F25", "F01", "Win+E", "Alt+F4", "10",
        ] {
            assert_eq!(canonical(text), None, "{text}");
        }
    }

    #[test]
    fn a_change_can_be_taken_back() {
        let folder = std::env::temp_dir().join(format!("rise-undo-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).expect("folder");
        let (store, _) = Store::open(&folder.join("settings.json")).expect("settings");
        let settings = Mutex::new(store);
        let shortcuts = Shortcuts::new(&settings);
        let has = |key: &str| shortcuts.use_of(key).owner == Some("next");

        shortcuts.undo().expect("nothing to do");
        shortcuts.give("next", "F2", None).expect("given");
        assert!(has("F2") && shortcuts.is_custom());
        // The default keys, one change to them, and back: its own keys are there again.
        shortcuts.use_custom(false).expect("default");
        assert!(!has("F2"));
        shortcuts.give("next", "F3", None).expect("given");
        assert!(has("F3") && !has("F2"));
        shortcuts.undo().expect("undone");
        assert!(!has("F3") && !shortcuts.is_custom());
        shortcuts.use_custom(true).expect("custom");
        assert!(has("F2"));
        shortcuts.undo().expect("nothing to do");
        assert!(has("F2"));
        shortcuts.reset_all().expect("reset");
        shortcuts.use_custom(true).expect("custom");
        assert!(!has("F2"));
        let _ = std::fs::remove_dir_all(folder);
    }

    #[test]
    fn an_extension_has_its_own_keys() {
        let key = |key: &str, ctrl, shift| {
            Some(ExtensionKey {
                key: key.to_owned(),
                ctrl,
                shift,
            })
        };
        let keys = [
            None,
            key("i", true, false),
            key("Number1", false, true),
            key("Escape", false, false),
        ];
        let with = |pressed| extension_with(pressed, &keys);
        assert_eq!(with("Ctrl+I"), Some(1));
        assert_eq!(with("Shift+1"), Some(2));
        assert_eq!(with("Escape"), Some(3));
        for none in ["I", "Ctrl+Shift+I", "Ctrl+Alt+I", "1", ""] {
            assert_eq!(with(none), None, "{none}");
        }
    }

    #[test]
    fn keys_move_between_actions_and_back() {
        let folder = std::env::temp_dir().join(format!("rise-shortcuts-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).expect("folder");
        let (store, _) = Store::open(&folder.join("settings.json")).expect("settings");
        let settings = Mutex::new(store);
        let shortcuts = Shortcuts::new(&settings);
        let find = |id: &str| {
            let mut all = shortcuts.all().into_iter();
            all.find(|own| own.id == id).expect("known")
        };
        let keys = |id: &str| find(id).keys;
        assert_eq!(shortcuts.all(), usual());

        shortcuts
            .give("next", "Shift+Ctrl+N", Some("Shift+N"))
            .expect("given");
        assert_eq!(keys("next"), ["Ctrl+Shift+N"]);
        assert!(find("next").is_changed);
        assert!(!find("previous").is_changed);

        // Another action's key is moved, not shared.
        assert_eq!(shortcuts.use_of("M").owner, Some("mute"));
        shortcuts.give("next", "M", None).expect("given");
        assert_eq!(keys("next"), ["Ctrl+Shift+N", "M"]);
        assert!(keys("mute").is_empty() && find("mute").is_changed);

        // Giving a key it has already changes nothing, or takes the place of the other.
        shortcuts.give("next", "M", Some("M")).expect("given");
        assert_eq!(keys("next"), ["Ctrl+Shift+N", "M"]);
        shortcuts
            .give("next", "M", Some("Ctrl+Shift+N"))
            .expect("given");
        assert_eq!(keys("next"), ["M"]);

        shortcuts.reset("mute").expect("reset");
        assert_eq!((keys("mute"), keys("next")), (vec!["M".to_owned()], vec![]));
        shortcuts.take("playPause", "K").expect("taken");
        assert_eq!(keys("playPause"), ["Space", "P", "Ctrl+P"]);
        assert!(shortcuts.give("next", "Escape", None).is_err());
        assert!(shortcuts.give("nothing", "A", None).is_err());
        assert!(!shortcuts.use_of("Alt+F4").is_usable);

        // The listener's own are kept while the usual ones are in use.
        let preset = |name: &str| lock(&settings).set(SHORTCUT_PRESET, &Value::from(name));
        preset("Default").expect("set");
        assert_eq!(shortcuts.all(), usual());
        preset("Custom").expect("set");
        assert!(keys("next").is_empty());
        let _ = std::fs::remove_dir_all(&folder);
    }

    #[test]
    fn a_damaged_layout_is_passed_over() {
        let all = parse("next\tM\tnonsense\nnobody\tA\nprevious\tM\tB\nnext\tC\n\n");
        let keys = |id: &str| &all.iter().find(|own| own.id == id).expect("known").keys;
        assert_eq!(
            (keys("next"), keys("previous")),
            (&vec!["M".to_owned()], &vec!["B".to_owned()])
        );
        assert!(keys("mute").is_empty());
    }
}
