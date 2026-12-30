//! What an extension asks the player to do. It sends a name and a payload of its own making; what
//! that means is decided here, and the shell only carries it out.

use serde::Serialize;
use serde_json::Value;

use crate::text::is_blank;

#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(tag = "do", rename_all = "camelCase", rename_all_fields = "camelCase")]
pub enum Action {
    Seek {
        position_ms: f64,
    },
    ShowVisualisation,
    /// Back to the album art.
    LeaveVisualiser,
    CloseSidebar,
    ToggleSidebarPin,
    /// The extension is about to write these files, so none of them may be in use.
    Write {
        paths: Vec<String>,
    },
    /// Have the listener pick files to play.
    PickFiles,
    /// Have the listener pick folders for the library.
    PickFolders,
    OpenSettings {
        is_lyrics: bool,
    },
    Open {
        paths: Vec<String>,
    },
    Queue {
        paths: Vec<String>,
        start_index: i32,
    },
    Shuffle {
        paths: Vec<String>,
    },
    /// Stops playing anything in this folder, which may be about to go.
    CloseUnder {
        root: String,
    },
    /// Someone a song credits, such as its writer.
    ShowPerson {
        name: String,
    },
    ShowNotice {
        message: String,
        glyph: Option<String>,
    },
}

fn text<'a>(payload: &'a Value, name: &str) -> Option<&'a str> {
    payload.get(name)?.as_str()
}

/// `None` without a list; entries that are no path are left out.
fn paths_of(payload: &Value) -> Option<Vec<String>> {
    let entries = payload.get("paths")?.as_array()?.iter();
    let paths = entries
        .filter_map(Value::as_str)
        .filter(|path| !is_blank(path));
    Some(paths.map(str::to_owned).collect())
}

fn some_paths(payload: &Value) -> Option<Vec<String>> {
    paths_of(payload).filter(|paths| !paths.is_empty())
}

fn filled(payload: &Value, name: &str) -> Option<String> {
    let text = text(payload, name).filter(|text| !is_blank(text));
    text.map(str::to_owned)
}

/// What to do for a request or event; `None` when it is not for the player, or leaves out what it
/// needs.
pub fn action(name: &str, payload: &Value) -> Option<Action> {
    Some(match name {
        "player.seek" => Action::Seek {
            position_ms: payload.get("positionMs")?.as_f64()?,
        },
        "player.showVisualisation" => Action::ShowVisualisation,
        "player.reopenAsAlbumArt" => Action::LeaveVisualiser,
        "player.closeSidebar" => Action::CloseSidebar,
        "player.toggleSidebarPin" => Action::ToggleSidebarPin,
        // The extension writes whether or not it says to where.
        "player.writeWithPlaybackPaused" => Action::Write {
            paths: paths_of(payload)
                .unwrap_or_else(|| filled(payload, "path").into_iter().collect()),
        },
        "player.openMedia" => Action::PickFiles,
        "player.addMediaFolders" => Action::PickFolders,
        "player.openSettings" => Action::OpenSettings {
            is_lyrics: text(payload, "page") == Some("lyrics"),
        },
        "host.openPaths" => Action::Open {
            paths: some_paths(payload)?,
        },
        "host.queuePaths" => Action::Queue {
            paths: some_paths(payload)?,
            start_index: payload
                .get("startIndex")
                .and_then(Value::as_i64)
                .and_then(|index| i32::try_from(index).ok())
                .unwrap_or(0),
        },
        "host.shufflePaths" => Action::Shuffle {
            paths: some_paths(payload)?,
        },
        "host.closePathsUnderRoot" => Action::CloseUnder {
            root: filled(payload, "rootPath")?,
        },
        "host.showPerson" => Action::ShowPerson {
            name: filled(payload, "name")?,
        },
        "host.showNotice" => Action::ShowNotice {
            message: filled(payload, "message")?,
            glyph: text(payload, "glyph").map(str::to_owned),
        },
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn paths_are_played_queued_or_shuffled() {
        let paths = vec!["a.mp3".to_owned(), "b.mp3".to_owned()];
        let sent = json!({"paths": ["a.mp3", " ", 3, null, "b.mp3"], "startIndex": 1});
        assert_eq!(
            action("host.openPaths", &sent),
            Some(Action::Open {
                paths: paths.clone()
            })
        );
        assert_eq!(
            action("host.queuePaths", &sent),
            Some(Action::Queue {
                paths: paths.clone(),
                start_index: 1
            })
        );
        assert_eq!(
            action(
                "host.queuePaths",
                &json!({"paths": ["a.mp3"], "startIndex": "x"})
            ),
            Some(Action::Queue {
                paths: vec!["a.mp3".into()],
                start_index: 0
            })
        );
        assert_eq!(
            action("host.shufflePaths", &sent),
            Some(Action::Shuffle { paths })
        );
    }

    #[test]
    fn a_request_without_what_it_needs_does_nothing() {
        for (name, payload) in [
            ("host.openPaths", json!({"paths": [" "]})),
            ("host.openPaths", json!({"paths": "a.mp3"})),
            ("host.queuePaths", Value::Null),
            ("host.closePathsUnderRoot", json!({"rootPath": " "})),
            ("host.showPerson", json!({"name": 4})),
            ("host.showNotice", json!([])),
            ("player.seek", json!({"positionMs": "1"})),
            ("player.position", json!({"positionMs": 1})),
        ] {
            assert_eq!(action(name, &payload), None, "{name} {payload}");
        }
    }

    #[test]
    fn files_are_written_whatever_is_said_of_them() {
        let write = |payload| action("player.writeWithPlaybackPaused", &payload);
        let to = |paths: &[&str]| {
            let paths = paths.iter().map(|path| (*path).to_owned()).collect();
            Some(Action::Write { paths })
        };
        assert_eq!(write(json!({"path": "a"})), to(&["a"]));
        assert_eq!(write(json!({"path": "a", "paths": ["b"]})), to(&["b"]));
        assert_eq!(write(Value::Null), to(&[]));
    }

    #[test]
    fn the_rest_is_read_as_the_shell_takes_it() {
        let sent = |name, payload| serde_json::to_value(action(name, &payload)).expect("json");
        assert_eq!(
            sent("player.seek", json!({"positionMs": 1500})),
            json!({"do": "seek", "positionMs": 1500.0})
        );
        assert_eq!(
            sent("player.openSettings", json!({"page": "lyrics"})),
            json!({"do": "openSettings", "isLyrics": true})
        );
        assert_eq!(
            sent("player.openSettings", Value::Null),
            json!({"do": "openSettings", "isLyrics": false})
        );
        assert_eq!(
            sent("host.showNotice", json!({"message": "Saved"})),
            json!({"do": "showNotice", "message": "Saved", "glyph": null})
        );
        assert_eq!(
            sent("host.closePathsUnderRoot", json!({"rootPath": "D:/Music"})),
            json!({"do": "closeUnder", "root": "D:/Music"})
        );
    }
}
