//! macOS tells its settings for the network that is used now.

use crate::unix::run;

pub fn script() -> Option<String> {
    let answer = run("scutil", &["--proxy"])?;
    in_settings(&String::from_utf8(answer).ok()?)
}

fn in_settings(settings: &str) -> Option<String> {
    let value = |wanted: &str| {
        let mut lines = settings.lines().filter_map(|line| line.split_once(" : "));
        let found = lines.find(|(name, _)| name.trim() == wanted)?;
        Some(found.1.trim())
    };
    if value("ProxyAutoConfigEnable")? != "1" {
        return None;
    }
    let address = value("ProxyAutoConfigURLString")?;
    (!address.is_empty()).then(|| address.to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_settings_are_read() {
        let settings = "<dictionary> {\n  HTTPEnable : 0\n  ProxyAutoConfigEnable : 1\n  ProxyAutoConfigURLString : http://a.example/proxy.pac\n}\n";
        let address = in_settings(settings);
        assert_eq!(address.as_deref(), Some("http://a.example/proxy.pac"));
        assert_eq!(
            in_settings(&settings.replace("Enable : 1", "Enable : 0")),
            None
        );
        assert_eq!(in_settings("<dictionary> {\n}\n"), None);
    }
}
