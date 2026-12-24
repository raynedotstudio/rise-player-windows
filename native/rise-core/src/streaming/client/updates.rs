//! Whether there is a newer version of the app.

use serde::Serialize;
use serde_json::Value;

use super::net::Request;
use super::Client;
use crate::files::version_numbers;

const LATEST: &str =
    "https://api.github.com/repos/raynedotstudio/Rise-Media-Player/releases/latest";

/// A version of the app, and the page to get it from.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Release {
    pub version: String,
    pub page_url: String,
}

fn parse(json: &[u8]) -> Option<Release> {
    let root: Value = serde_json::from_slice(json).ok()?;
    let is_public = ["draft", "prerelease"]
        .iter()
        .all(|name| root.get(name).and_then(Value::as_bool) == Some(false));
    let text = |name: &str| root.get(name).and_then(Value::as_str).unwrap_or("");
    let release = Release {
        version: text("tag_name").trim_start_matches(['v', 'V']).to_owned(),
        page_url: text("html_url").to_owned(),
    };
    (is_public && !release.page_url.is_empty()).then_some(release)
}

impl Client {
    /// The latest release when it is newer than `current`; `None` too when nobody could be asked.
    pub async fn newer_release(&self, current: &str) -> Option<Release> {
        let mut request = Request::get(LATEST)
            .header("User-Agent", "RiseMediaPlayer")
            .header("Accept", "application/vnd.github+json")
            .at_most(1024 * 1024);
        request.is_extra = true;
        let release = parse(&self.net.public(request).await?)?;
        let (new, old) = (
            version_numbers(&release.version)?,
            version_numbers(current)?,
        );
        (new > old).then_some(release)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn drafts_and_previews_are_not_releases() {
        let json = |draft: bool| {
            format!(
                r#"{{"draft":{draft},"prerelease":false,"tag_name":"v1.2","html_url":"https://g"}}"#
            )
        };
        let release = parse(json(false).as_bytes()).expect("a release");
        assert_eq!(release.version, "1.2");
        assert_eq!(parse(json(true).as_bytes()), None);
        assert_eq!(parse(b"{}"), None);
    }
}
