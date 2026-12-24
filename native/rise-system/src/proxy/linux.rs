//! Each desktop of Linux keeps its settings in a place of its own.

use std::path::PathBuf;

use crate::unix::run;

pub fn script() -> Option<String> {
    let variable = |name| std::env::var(name).ok().filter(|value| !value.is_empty());
    if let Some(address) = variable("auto_proxy") {
        return Some(address);
    }
    let desktop = variable("XDG_CURRENT_DESKTOP").unwrap_or_default();
    if desktop.split(':').any(|name| name == "KDE") {
        let folder = variable("XDG_CONFIG_HOME").map(PathBuf::from);
        let folder = folder.or_else(|| Some(PathBuf::from(variable("HOME")?).join(".config")))?;
        let settings = std::fs::read_to_string(folder.join("kioslaverc")).ok()?;
        return in_kde(&settings);
    }
    let setting = |name| {
        let answer = run("gsettings", &["get", "org.gnome.system.proxy", name])?;
        in_gnome(&String::from_utf8(answer).ok()?)
    };
    if setting("mode")? != "auto" {
        return None;
    }
    setting("autoconfig-url")
}

/// The text in an answer of `gsettings`, which puts it in quotes.
fn in_gnome(answer: &str) -> Option<String> {
    let text = answer.trim().trim_matches(['\'', '"']);
    (!text.is_empty()).then(|| text.to_owned())
}

fn in_kde(settings: &str) -> Option<String> {
    let is_other = |line: &&str| line.trim() != "[Proxy Settings]";
    let group = settings.lines().skip_while(is_other).skip(1);
    let group: Vec<_> = group
        .take_while(|line| !line.trim_start().starts_with('['))
        .filter_map(|line| line.split_once('='))
        .map(|(name, value)| (name.trim(), value.trim()))
        .collect();
    let value = |wanted| group.iter().find(|(name, _)| *name == wanted);
    // 0 is no proxy, 1 a fixed one, 2 a script, 3 a search for one, 4 the environment.
    if value("ProxyType")?.1 != "2" {
        return None;
    }
    let (_, address) = value("Proxy Config Script")?;
    (!address.is_empty()).then(|| (*address).to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_settings_of_the_desktops_are_read() {
        let address = Some("http://a.example/proxy.pac".to_owned());
        assert_eq!(in_gnome("'http://a.example/proxy.pac'\n"), address);
        assert_eq!(in_gnome("''\n"), None);
        let kde = "[Other]\nProxyType=1\n\n[Proxy Settings]\nProxy Config Script=http://a.example/proxy.pac\nProxyType=2\n\n[More]\nProxyType=0\n";
        assert_eq!(in_kde(kde), address);
        assert_eq!(in_kde(&kde.replace("=2", "=1")), None);
        assert_eq!(in_kde(""), None);
    }
}
