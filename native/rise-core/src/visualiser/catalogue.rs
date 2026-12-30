//! The presets there are to download: projectM's collection for `MilkDrop`, and the ones that came
//! with Winamp for AVS. The list is part of the app, so that it can be looked through without asking
//! a server for all of it.

use serde::Serialize;

use crate::text::encode_component;

// The files move and go when their authors ask for it, so they are asked for by name and not kept here.
const MILKDROP: &str =
    "https://raw.githubusercontent.com/projectM-visualizer/presets-cream-of-the-crop/master/";
const AVS: &str = "https://raw.githubusercontent.com/aidinabedi/avs4unity/HEAD/";
const AVS_CATEGORY: &str = "Avs";

/// The kinds of picture there are, as the collections sort them.
pub const CATEGORIES: [&str; 11] = [
    "Dancer",
    "Drawing",
    "Fractal",
    "Geometric",
    "Hypnotic",
    "Particles",
    "Reaction",
    "Sparkle",
    "Supernova",
    "Waveform",
    AVS_CATEGORY,
];

/// What a preset is called and who made it: its file is named "who made it - what it is".
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Name {
    pub author: String,
    pub title: String,
}

impl Name {
    pub fn of(file: &str) -> Self {
        let name = match file.rsplit_once('.') {
            Some((name, _)) if !name.is_empty() => name,
            _ => file,
        };
        let (author, title) = name.split_once(" - ").unwrap_or(("", name));
        let (author, title) = (author.trim(), title.trim());
        Self {
            author: author.to_owned(),
            title: if title.is_empty() { name } else { title }.to_owned(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Preset {
    /// Where it is in its collection.
    pub path: String,
    pub category: String,
    /// What the file is called once it is here, which is also the id of the preset.
    pub file_name: String,
    pub url: String,
    #[serde(flatten)]
    pub name: Name,
}

/// Reads the list. A line that starts with a slash names the collection and folder of those after it.
pub fn read(list: &str) -> Vec<Preset> {
    let (mut folder, mut is_avs) = ("", false);
    let mut presets = Vec::new();
    for line in list.lines().map(str::trim_end) {
        if let Some(place) = line.strip_prefix('/') {
            let (collection, rest) = place.split_once('/').unwrap_or((place, ""));
            (folder, is_avs) = (rest, collection == "avs");
        } else if !line.is_empty() {
            presets.push(preset(folder, line, is_avs));
        }
    }
    presets
}

fn preset(folder: &str, file: &str, is_avs: bool) -> Preset {
    let folder = folder.trim_end_matches('/');
    let slash = if folder.is_empty() { "" } else { "/" };
    let path = format!("{folder}{slash}{file}");
    let category = match path.split_once('/') {
        Some((first, _)) if !is_avs => first,
        _ => AVS_CATEGORY,
    };
    let parts: Vec<String> = path.split('/').map(encode_component).collect();
    let server = if is_avs { AVS } else { MILKDROP };
    let name = path.rsplit('/').next().unwrap_or(&path);
    let is_bad = |c: char| c.is_control() || r#"<>:"/\|?*"#.contains(c);
    Preset {
        name: Name::of(name),
        category: category.to_owned(),
        file_name: name.replace(is_bad, "_"),
        url: format!("{server}{}", parts.join("/")),
        path,
    }
}

/// The positions of the presets of a category (any when it is empty) that have every word of `text`
/// in their path, but for those that are here already, by file name.
pub fn find(presets: &[Preset], category: &str, text: &str, here: &[String]) -> Vec<usize> {
    let words: Vec<String> = text.split_whitespace().map(str::to_lowercase).collect();
    let here: std::collections::HashSet<String> =
        here.iter().map(|name| name.to_lowercase()).collect();
    let is_wanted = |preset: &Preset| {
        (category.is_empty() || preset.category == category)
            && !here.contains(&preset.file_name.to_lowercase())
            && (words.is_empty() || {
                let path = preset.path.to_lowercase();
                words.iter().all(|word| path.contains(word))
            })
    };
    let wanted = presets.iter().enumerate().filter(|(_, p)| is_wanted(p));
    wanted.map(|(at, _)| at).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    const LIST: &str =
        "/milk/Dancer/Aurora\r\n$$$ Royal - a?.milk\r\n\r\nGeiss - Sun.milk\n/avs/Whacko\nJust Dots.avs\n";

    #[test]
    fn presets_are_named_after_where_they_are() {
        let all = read(LIST);
        assert_eq!(all.len(), 3);
        assert_eq!(all[0].category, "Dancer");
        assert_eq!(all[0].file_name, "$$$ Royal - a_.milk");
        assert!(all[0]
            .url
            .ends_with("master/Dancer/Aurora/%24%24%24%20Royal%20-%20a%3F.milk"));
        assert_eq!(all[2].category, "Avs");
        assert!(all[2].url.ends_with("HEAD/Whacko/Just%20Dots.avs"));
        assert!(CATEGORIES.contains(&all[2].category.as_str()));
    }

    #[test]
    fn a_file_says_who_made_it() {
        let name = |file| {
            let name = Name::of(file);
            (name.author, name.title)
        };
        let both = |author: &str, title: &str| (author.to_owned(), title.to_owned());
        assert_eq!(name("Geiss - Sun - v1.2.milk"), both("Geiss", "Sun - v1.2"));
        assert_eq!(name("Just Dots.avs"), both("", "Just Dots"));
        assert_eq!(name("Bars"), both("", "Bars"));
    }

    #[test]
    fn a_search_goes_by_every_word() {
        let all = read(LIST);
        assert_eq!(find(&all, "", "SUN  aurora", &[]), [1]);
        assert_eq!(find(&all, "Avs", "", &[]), [2]);
        assert_eq!(find(&all, "", "", &["geiss - sun.MILK".into()]), [0, 2]);
    }
}
