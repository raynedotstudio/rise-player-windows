//! Apple's XML property lists. A dictionary in one is a flat run of alternating key and value
//! elements.

use std::collections::HashMap;

use quick_xml::events::Event;
use quick_xml::Reader;

/// Real lists go a few deep. Reading what was parsed is recursive, so there is a limit.
const DEEPEST: usize = 64;

/// An element of a property list.
#[derive(Debug, Default, Clone, PartialEq, Eq)]
pub struct Element {
    name: String,
    text: String,
    children: Vec<Element>,
}

/// The simple values of a dictionary, whatever the case of their keys.
#[derive(Debug, Default)]
pub(super) struct Values(HashMap<String, String>);

impl Values {
    /// The value called `key`, or nothing.
    pub fn text(&self, key: &str) -> &str {
        self.0.get(&key.to_lowercase()).map_or("", String::as_str)
    }

    pub fn is_true(&self, key: &str) -> bool {
        self.text(key).eq_ignore_ascii_case("true")
    }

    /// A size in bytes; 0 when there is none that makes sense.
    pub fn size(&self, key: &str) -> i64 {
        self.text(key).parse().map_or(0, |size: i64| size.max(0))
    }

    pub fn set(&mut self, key: &str, value: String) {
        self.0.insert(key.to_lowercase(), value);
    }
}

impl Element {
    /// The `plist` element; `None` when the text is empty or is not well-formed. A device can send
    /// a list that is cut short, or an iPod hold a damaged one: then nothing in it is known.
    pub fn parse(xml: &str) -> Option<Self> {
        let mut reader = Reader::from_str(xml.trim_start_matches('\u{FEFF}'));
        let mut open: Vec<Self> = Vec::new();
        let mut root = None;
        loop {
            let done = match reader.read_event().ok()? {
                Event::Start(start) => {
                    // There is one root.
                    if root.is_some() || open.len() >= DEEPEST {
                        return None;
                    }
                    open.push(Self::called(start.local_name().as_ref()));
                    None
                }
                Event::Empty(start) => Some(Self::called(start.local_name().as_ref())),
                Event::End(_) => Some(open.pop()?),
                Event::Text(text) => {
                    if let Some(element) = open.last_mut() {
                        element.text.push_str(&text.unescape().ok()?);
                    }
                    None
                }
                Event::CData(text) => {
                    if let Some(element) = open.last_mut() {
                        element.text.push_str(&String::from_utf8_lossy(&text));
                    }
                    None
                }
                Event::Eof => return root.filter(|_| open.is_empty()),
                Event::Comment(_) | Event::Decl(_) | Event::PI(_) | Event::DocType(_) => None,
            };
            match (done, open.last_mut()) {
                (Some(done), Some(parent)) => parent.children.push(done),
                (Some(done), None) if root.is_none() => root = Some(done),
                (Some(_), None) => return None,
                (None, _) => {}
            }
        }
    }

    fn called(name: &[u8]) -> Self {
        Self {
            name: String::from_utf8_lossy(name).into_owned(),
            ..Self::default()
        }
    }

    /// The first element of this kind directly inside.
    pub fn child(&self, name: &str) -> Option<&Self> {
        self.children.iter().find(|c| c.name == name)
    }

    pub fn elements<'a>(&'a self, name: &'a str) -> impl Iterator<Item = &'a Self> {
        self.children.iter().filter(move |c| c.name == name)
    }

    /// What a dictionary has under each key.
    pub fn entries(&self) -> impl Iterator<Item = (&str, &Self)> {
        let mut key = None;
        self.children.iter().filter_map(move |element| {
            if element.name == "key" {
                key = Some(element.text.as_str());
                return None;
            }
            key.take().map(|key| (key, element))
        })
    }

    pub fn entry(&self, key: &str) -> Option<&Self> {
        self.entries().find(|(name, _)| *name == key).map(|e| e.1)
    }

    /// The value as text, when it is a string or a whole number.
    pub fn scalar(&self) -> Option<&str> {
        matches!(self.name.as_str(), "string" | "integer").then(|| self.text.trim())
    }

    /// A size in bytes under `key`; 0 when there is none that makes sense.
    pub fn size(&self, key: &str) -> i64 {
        let number = self.entry(key).filter(|value| value.name == "integer");
        number.map_or(0, |n| n.text.trim().parse().map_or(0, |n: i64| n.max(0)))
    }

    pub fn is_dict(&self) -> bool {
        self.name == "dict"
    }

    /// The strings, whole numbers and booleans of a dictionary.
    pub(super) fn values(&self) -> Values {
        let mut values = Values::default();
        for (key, value) in self.entries() {
            if let Some(text) = value.scalar() {
                values.set(key.trim(), text.to_owned());
            } else if matches!(value.name.as_str(), "true" | "false") {
                values.set(key.trim(), value.name.clone());
            }
        }
        values
    }
}

/// The simple values of the dictionary a property list holds; none when it cannot be read.
pub(super) fn values(xml: &str) -> Values {
    let list = Element::parse(xml);
    let dict = list.as_ref().and_then(|list| list.child("dict"));
    dict.map(Element::values).unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_dictionary_is_read_by_key_in_any_case() {
        let values = values(
            r#"<?xml version="1.0"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict><key>ProductType</key><string> A &amp; B </string>
            <key>Size</key><integer>12</integer><key>On</key><true/>
            <key>Inner</key><dict><key>Size</key><integer>9</integer></dict></dict></plist>"#,
        );
        assert_eq!(values.text("producttype"), "A & B");
        assert_eq!(values.size("Size"), 12);
        assert!(values.is_true("On"));
        assert_eq!(values.text("Inner"), "");
    }

    #[test]
    fn a_list_that_is_cut_short_is_not_read() {
        assert_eq!(Element::parse("<plist><dict><key>A</key><string>b"), None);
        assert_eq!(Element::parse(""), None);
        assert_eq!(Element::parse("<a/><b/>"), None);
        assert_eq!(Element::parse(&"<a>".repeat(1000)), None);
    }
}
