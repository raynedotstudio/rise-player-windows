//! The equaliser: its presets, the filter that makes the engine apply it, and the file it shares
//! with the separate equaliser app, whichever of the two changed it last.

use std::path::Path;
use std::time::{SystemTime, UNIX_EPOCH};
use std::{fs, io};

use serde::{Deserialize, Serialize};

use crate::error::{CoreError, CoreResult};
use crate::files;

/// The middle of each band, in hertz.
const FREQUENCIES: [u32; 9] = [62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
/// The most a band is raised or lowered, in decibels.
const LARGEST_GAIN: f64 = 12.0;
/// A smaller gain cannot be heard.
const SMALLEST_GAIN: f64 = 0.05;
/// The profile that turns the equaliser off.
const OFF: &str = "Off";
/// The equaliser app can change all of Windows' sound itself; the player then leaves it alone.
const WINDOWS: &str = "Windows";

/// The file. The equaliser app reads and writes these names.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", default)]
struct State {
    enabled: bool,
    profile: Option<String>,
    target: Option<String>,
    /// The gain of each band, in decibels.
    bands: Option<Vec<f64>>,
    /// Differs after every change: the time, in 100 ns since the year 1.
    revision: i64,
}

impl Default for State {
    fn default() -> Self {
        Self {
            enabled: true,
            profile: Some("Flat".into()),
            target: Some("RiseMediaPlayer".into()),
            bands: None,
            revision: 0,
        }
    }
}

/// What the player needs to know of the equaliser.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Equaliser {
    pub profile: String,
    /// The engine's `af`; empty when there is nothing to change.
    pub filter: String,
    /// Differs after every change; 0 when nothing was ever chosen.
    pub revision: i64,
}

impl From<State> for Equaliser {
    fn from(state: State) -> Self {
        Self {
            filter: filter(&state),
            profile: state.profile.unwrap_or_default(),
            revision: state.revision,
        }
    }
}

/// The gain of each band of a preset, by its name. One without a name of its own is flat.
fn preset(profile: &str) -> [f64; 9] {
    match profile {
        "BassBoost" => [8.0, 6.5, 4.0, 1.5, 0.0, 0.0, 0.0, 0.0, 0.0],
        "Vocal" => [-4.0, -2.5, 0.0, 3.0, 6.0, 6.0, 3.5, 1.0, 0.0],
        "TrebleBoost" => [0.0, 0.0, 0.0, 0.0, 0.0, 2.5, 5.5, 7.5, 8.0],
        "NightMode" => [2.5, 1.5, 0.0, 0.0, 1.5, 1.5, 0.0, -1.5, -2.5],
        "Cinema" => [6.0, 4.5, 2.5, 0.0, 0.0, 2.0, 3.5, 4.0, 2.5],
        _ => [0.0; 9],
    }
}

fn filter(state: &State) -> String {
    let is = |value: &Option<String>, name: &str| {
        value
            .as_deref()
            .is_some_and(|value| value.eq_ignore_ascii_case(name))
    };
    if !state.enabled || is(&state.profile, OFF) || is(&state.target, WINDOWS) {
        return String::new();
    }
    let bands = state.bands.as_deref().unwrap_or_default();
    if bands.len() != FREQUENCIES.len() {
        return String::new();
    }
    let filters: Vec<String> = FREQUENCIES
        .iter()
        .zip(bands)
        .map(|(frequency, gain)| (frequency, gain.clamp(-LARGEST_GAIN, LARGEST_GAIN)))
        .filter(|(_, gain)| gain.abs() > SMALLEST_GAIN)
        .map(|(frequency, gain)| {
            let gain = (gain * 100.0).round() / 100.0;
            format!("equalizer=f={frequency}:width_type=o:width=1.2:g={gain}")
        })
        .collect();
    if filters.is_empty() {
        return String::new();
    }
    format!("lavfi=[{}]", filters.join(","))
}

/// What the file at `path` says. Without a file, the equaliser is flat.
pub fn read(path: &Path) -> CoreResult<Equaliser> {
    let json = match fs::read(path) {
        Ok(json) => json,
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            return Ok(State::default().into());
        }
        Err(error) => return Err(CoreError::io(path, error)),
    };
    let json = json.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(&json);
    let state: State =
        serde_json::from_slice(json).map_err(|error| CoreError::parse("equaliser", &error))?;
    Ok(state.into())
}

/// Chooses a preset, and tells the equaliser app through the file at `path`. A file that cannot be
/// written changes nothing here: the preset still applies to the player.
pub fn choose(path: &Path, profile: &str) -> (Equaliser, CoreResult<()>) {
    let state = State {
        enabled: profile != OFF,
        profile: Some(profile.to_owned()),
        bands: Some(preset(profile).to_vec()),
        revision: revision_now(),
        ..State::default()
    };
    let written = serde_json::to_vec(&state)
        .map_err(|error| CoreError::parse("equaliser", &error))
        .and_then(|json| files::write_whole(path, &json).map_err(|e| CoreError::io(path, e)));
    (state.into(), written)
}

fn revision_now() -> i64 {
    const UNIX_EPOCH_TICKS: i64 = 621_355_968_000_000_000;
    let since = SystemTime::now().duration_since(UNIX_EPOCH);
    let ticks = since.map_or(0, |time| time.as_nanos() / 100);
    UNIX_EPOCH_TICKS + i64::try_from(ticks).unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn with(bands: &[f64]) -> State {
        State {
            bands: Some(bands.to_vec()),
            ..State::default()
        }
    }

    #[test]
    fn only_bands_that_change_something_are_filtered() {
        let bands = [20.0, 0.04, -2.5, 0.0, 1.256, 0.0, 0.0, 0.0, -13.0];
        assert_eq!(
            filter(&with(&bands)),
            "lavfi=[equalizer=f=62:width_type=o:width=1.2:g=12,\
             equalizer=f=250:width_type=o:width=1.2:g=-2.5,\
             equalizer=f=1000:width_type=o:width=1.2:g=1.26,\
             equalizer=f=16000:width_type=o:width=1.2:g=-12]"
        );
        assert_eq!(filter(&with(&[0.0; 9])), "");
        assert_eq!(filter(&with(&[5.0; 3])), "");
        assert_eq!(filter(&State::default()), "");
    }

    #[test]
    fn it_is_left_out_when_it_is_off_or_changes_all_sound() {
        let on = with(&[5.0; 9]);
        assert_ne!(filter(&on), "");
        for off in [
            State {
                enabled: false,
                ..on.clone()
            },
            State {
                profile: Some("off".into()),
                ..on.clone()
            },
            State {
                target: Some("WINDOWS".into()),
                ..on
            },
        ] {
            assert_eq!(filter(&off), "");
        }
    }

    #[test]
    fn the_file_is_shared_with_the_equaliser_app() {
        let folder = std::env::temp_dir().join(format!("rise-equaliser-{}", std::process::id()));
        let file = folder.join("equaliser.json");
        let none = read(&file).expect("no file");
        assert_eq!((none.profile.as_str(), none.revision), ("Flat", 0));

        let (chosen, written) = choose(&file, "BassBoost");
        written.expect("written");
        assert!(chosen.filter.contains("f=62:width_type=o:width=1.2:g=8,"));
        // Between the years 2020 and 2200.
        assert!((637_134_336_000_000_000..693_937_152_000_000_000).contains(&chosen.revision));
        assert_eq!(read(&file).expect("a state"), chosen);
        let json: serde_json::Value =
            serde_json::from_slice(&fs::read(&file).expect("a file")).expect("json");
        assert_eq!(json["Enabled"], true);
        assert_eq!(json["Profile"], "BassBoost");
        assert_eq!(json["Target"], "RiseMediaPlayer");
        assert_eq!(json["Bands"][1], 6.5);

        let (off, _) = choose(&file, "Off");
        assert_eq!((off.profile.as_str(), off.filter.as_str()), ("Off", ""));

        let app = "\u{feff}{\n \"Profile\": \"Custom\", \"Bands\": [3,0,0,0,0,0,0,0,0], \"Revision\": 7, \"New\": 1 }";
        fs::write(&file, app).expect("write");
        let state = read(&file).expect("a state");
        assert_eq!((state.profile.as_str(), state.revision), ("Custom", 7));
        assert!(state.filter.ends_with("g=3]"));
        fs::write(&file, "{").expect("write");
        assert!(read(&file).is_err());
        let _ = fs::remove_dir_all(folder);
    }
}
