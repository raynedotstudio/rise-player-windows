//! What the system started the app for: its settings, media to open, extensions to install, or
//! something an extension does.

use std::path::Path;

use rise_core::media::formats::extension_of;
use rise_core::text::same_ignoring_case;
use serde::{Deserialize, Serialize};

use crate::cd::opened_with;

const SETTINGS_SCHEME: &str = "risems-settings:";
const SELF_TEST: &str = "--self-test";
const PACKAGE: &str = ".rmpx";

/// How the app was started.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Launch {
    /// The files it was started to open. `None` when it was started for something else.
    pub files: Option<Vec<String>>,
    /// The address of the app's own that was opened.
    pub address: String,
    /// What the system passed on as one text.
    pub arguments: String,
    pub command_line: Vec<String>,
}

/// What an extension is asked to do with a file, such as `--amm-properties`.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ForExtension {
    pub mode: String,
    pub path: String,
}

/// What to do for it.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Plan {
    /// Extensions to install.
    pub packages: Vec<String>,
    /// What to play.
    pub targets: Vec<String>,
    pub is_settings: bool,
    pub is_self_test: bool,
    pub extension: Option<ForExtension>,
}

/// Can wait for a disc drive.
pub fn plan(launch: &Launch) -> Plan {
    let files = launch.files.as_deref().unwrap_or_default();
    let has = |flag: &str| {
        launch
            .command_line
            .iter()
            .any(|a| same_ignoring_case(a, flag))
    };
    let mentions_test = |text: &str| text.to_ascii_lowercase().contains(SELF_TEST);
    let scheme = launch.address.get(..SETTINGS_SCHEME.len());
    Plan {
        packages: files
            .iter()
            .filter(|file| is_package(file))
            .cloned()
            .collect(),
        targets: targets(launch),
        is_settings: has("--settings")
            || scheme.is_some_and(|scheme| scheme.eq_ignore_ascii_case(SETTINGS_SCHEME)),
        is_self_test: has(SELF_TEST)
            || mentions_test(&launch.arguments)
            || mentions_test(&launch.address),
        extension: for_extension(&launch.command_line),
    }
}

/// Whether the system started the program to ask it for the items of the file manager's menu, and not
/// to show anything.
pub fn is_for_menu(command_line: &[String]) -> bool {
    let is_menu = |argument: &String| {
        ["--com-server", "-Embedding"]
            .iter()
            .any(|flag| same_ignoring_case(argument, flag))
    };
    command_line.iter().any(is_menu)
}

fn is_package(file: &str) -> bool {
    same_ignoring_case(&extension_of(file), PACKAGE)
}

fn for_extension(command_line: &[String]) -> Option<ForExtension> {
    let [mode, path, ..] = command_line else {
        return None;
    };
    let is_one = mode.starts_with("--") && Path::new(path).is_file();
    is_one.then(|| ForExtension {
        mode: mode.clone(),
        path: path.clone(),
    })
}

/// Each once, in the order they were given.
fn targets(launch: &Launch) -> Vec<String> {
    let given = match &launch.files {
        Some(files) => files.clone(),
        None if launch.arguments.trim().is_empty() => Vec::new(),
        None => vec![launch.arguments.clone()],
    };
    let mut found = opened(&given);
    if found.is_empty() {
        found = opened(&launch.command_line);
    }
    found
}

fn opened(given: &[String]) -> Vec<String> {
    let mut found: Vec<String> = Vec::new();
    for target in given.iter().filter_map(|argument| opened_with(argument)) {
        if !found.iter().any(|known| same_ignoring_case(known, &target)) {
            found.push(target);
        }
    }
    found
}

#[cfg(test)]
mod tests {
    use super::*;

    fn texts(given: &[&str]) -> Vec<String> {
        given.iter().map(|text| (*text).to_owned()).collect()
    }

    #[test]
    fn files_are_told_apart_and_opened_once() {
        let plan = plan(&Launch {
            files: Some(texts(&["a.mp3", "A.MP3", "b.RMPX", "notes.txt", "c.flac"])),
            command_line: texts(&["other.mp3"]),
            ..Launch::default()
        });
        assert_eq!(plan.packages, ["b.RMPX"]);
        assert_eq!(plan.targets, ["a.mp3", "c.flac"]);
        assert!(!plan.is_settings && !plan.is_self_test && plan.extension.is_none());
    }

    #[test]
    fn the_command_line_is_used_when_nothing_else_was_given() {
        let started = |arguments: &str| {
            plan(&Launch {
                arguments: arguments.into(),
                command_line: texts(&["--quiet", "x.mp3"]),
                ..Launch::default()
            })
        };
        assert_eq!(started("").targets, ["x.mp3"]);
        assert_eq!(started("\"y.mp3\"").targets, ["y.mp3"]);
        assert_eq!(started("nothing to play").targets, ["x.mp3"]);
    }

    #[test]
    fn settings_and_the_self_test_are_known_by_flag_and_address() {
        let by = |command_line: &[&str], address: &str, arguments: &str| {
            let plan = plan(&Launch {
                files: None,
                address: address.into(),
                arguments: arguments.into(),
                command_line: texts(command_line),
            });
            (plan.is_settings, plan.is_self_test)
        };
        assert_eq!(by(&["--SETTINGS"], "", ""), (true, false));
        assert_eq!(by(&[], "risems-settings:open", ""), (true, false));
        assert_eq!(by(&[], "RISEMS-SETTINGS://", ""), (true, false));
        assert_eq!(by(&[], "risems://", ""), (false, false));
        assert_eq!(by(&["--Self-Test"], "", ""), (false, true));
        assert_eq!(by(&[], "risems:--self-test", ""), (false, true));
        assert_eq!(by(&[], "", "x --self-test"), (false, true));
    }

    #[test]
    fn an_extension_is_given_a_file_that_is_there() {
        let file = std::env::temp_dir().join(format!("rise-launch-{}.txt", std::process::id()));
        std::fs::write(&file, b"1").expect("write");
        let path = file.to_string_lossy().into_owned();
        let asked = |command_line: &[&str]| for_extension(&texts(command_line));
        let found = asked(&["--amm-properties", &path, "more"]).expect("for an extension");
        assert_eq!(
            (found.mode.as_str(), &found.path),
            ("--amm-properties", &path)
        );
        assert_eq!(asked(&["amm-properties", &path]), None);
        assert_eq!(asked(&["--amm-properties"]), None);
        std::fs::remove_file(&file).expect("remove");
        assert_eq!(asked(&["--amm-properties", &path]), None);
    }

    #[test]
    fn the_menu_is_asked_for_by_flag() {
        assert!(is_for_menu(&texts(&["x", "-embedding"])));
        assert!(is_for_menu(&texts(&["--com-server"])));
        assert!(!is_for_menu(&texts(&["--settings"])));
    }
}
