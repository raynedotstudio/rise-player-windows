//! What an Apple device is, from what it says about itself: its model number, serial number, USB
//! product and the files an iPod keeps.

use std::fs;
use std::path::Path;

use serde::{Deserialize, Serialize};

use super::apple_looks::{Look, IPADS, IPAD_AIRS, IPAD_MINIS, IPAD_PROS, IPHONES};
use super::apple_models::{
    IPAD_CHIPS, IPHONE_CHIPS, MODEL_COLOURS, MODEL_STARTS, NUMBERED_COLOURS, PRODUCTS,
    SERIAL_ENDS_OF_3, SERIAL_ENDS_OF_4, SHADES, USB_PRODUCTS,
};
use super::plist::{self, Values};
use crate::text::is_blank;

/// Everything known about a device. Any of it can be missing.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Clues {
    /// Where an iPod's drive is. Its own description of itself is read from there.
    pub root_path: Option<String>,
    pub name: Option<String>,
    pub model: Option<String>,
    pub usb_product: Option<String>,
    pub serial: Option<String>,
    /// The revision the disk of an iPod reports.
    pub disk_revision: Option<String>,
    pub firmware: Option<String>,
    pub model_number: Option<String>,
    pub udid: Option<String>,
    /// A number, a shade such as `#d7d9d8`, or a name.
    pub colour: Option<String>,
    pub hardware_model: Option<String>,
}

/// What a device is.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Hardware {
    pub device_type: String,
    pub generation: String,
    pub color: String,
    pub software_version: String,
    pub model_number: String,
    pub serial_number: String,
    pub board_name: String,
    pub udid: String,
    /// The picture of it, among those the shell brings.
    pub icon_path: String,
}

/// The first that says anything, trimmed.
fn first<'a>(values: impl IntoIterator<Item = &'a str>) -> String {
    let filled = values.into_iter().map(str::trim).find(|v| !v.is_empty());
    filled.unwrap_or_default().to_owned()
}

fn text(value: Option<&String>) -> &str {
    value.map_or("", String::as_str)
}

/// The value beside `key`, whose rows are in no order.
fn beside<'a>(table: &[(&str, &'a str)], key: &str) -> Option<&'a str> {
    table.iter().find(|(name, _)| *name == key).map(|row| row.1)
}

/// Works out what a device is.
pub fn identify(clues: &Clues) -> Hardware {
    let read = |file: &str| {
        let folder = Path::new(clues.root_path.as_ref()?).join("iPod_Control/Device");
        let text = fs::read(folder.join(file)).ok()?;
        Some(String::from_utf8_lossy(&text).into_owned())
    };
    let about = read("SysInfo").unwrap_or_default();
    let more = read("SysInfoExtended").unwrap_or_default();
    identify_with(clues, &about, &more)
}

/// The same, with the text of the two files.
fn identify_with(clues: &Clues, about: &str, more: &str) -> Hardware {
    let more = plist::values(more);
    let lines = read_lines(about);

    let model_number = normal_model_number(&first([
        more.text("ModelNumStr"),
        lines.text("ModelNumStr"),
        text(clues.model_number.as_ref()),
    ]));
    let udid = first([text(clues.udid.as_ref())]);
    let serial_number = first([
        more.text("SerialNumber"),
        lines.text("pszSerialNumber"),
        text(clues.serial.as_ref()),
        &udid,
    ]);
    let board_name = first([
        more.text("ProductType"),
        lines.text("BoardHwName"),
        text(clues.hardware_model.as_ref()),
    ]);
    let kind = infer_kind(clues, about, &model_number, &serial_number, &board_name);
    let color = first([
        more.text("Color"),
        starts_with_any(MODEL_COLOURS, &model_number.to_uppercase()),
        &kind.colour,
        &colour_name(text(clues.colour.as_ref()), &model_number),
    ]);
    let software_version = first([
        text(clues.firmware.as_ref()),
        more.text("FirmwareVersion"),
        more.text("VisibleBuildID"),
        &read_build(lines.text("visibleBuildID")),
        &read_build(lines.text("buildID")),
        software_of_disk(&kind, text(clues.disk_revision.as_ref()).trim()),
    ]);
    let mut hardware = Hardware {
        device_type: kind.device,
        generation: kind.generation,
        color,
        software_version,
        model_number,
        serial_number,
        board_name,
        udid,
        icon_path: String::new(),
    };
    hardware.icon_path = icon_path(&hardware);
    hardware
}

/// The `key: value` lines of an iPod's `SysInfo`.
fn read_lines(text: &str) -> Values {
    let mut values = Values::default();
    for (key, value) in text.lines().filter_map(|line| line.split_once(':')) {
        let (key, value) = (key.trim(), value.trim());
        if !key.is_empty() && !value.is_empty() {
            values.set(key, value.to_owned());
        }
    }
    values
}

/// An iPod's own files have an `x` where the box says `M`.
fn normal_model_number(raw: &str) -> String {
    match raw.strip_prefix(['x', 'X']) {
        Some(rest) if raw.chars().count() >= 5 && rest.starts_with(char::is_alphabetic) => {
            format!("M{rest}")
        }
        _ => raw.to_owned(),
    }
}

/// The version in a build, such as `0x02418000 (2.4.1)`. Some have only the number.
fn read_build(raw: &str) -> String {
    let text = raw.trim();
    if let (Some(start), Some(end)) = (text.find('('), text.find(')')) {
        if end > start + 1 {
            return text[start + 1..end].trim().to_owned();
        }
    }
    let hex = text.strip_prefix("0x").or_else(|| text.strip_prefix("0X"));
    let hex = hex.unwrap_or(text);
    if hex.len() == 8 && hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        let build = u32::from_str_radix(hex, 16).unwrap_or(0);
        let major = build >> 24;
        if (1..30).contains(&major) {
            return format!("{major}.{}.{}", build >> 20 & 0xF, build >> 16 & 0xF);
        }
    }
    text.to_owned()
}

/// The software behind the revision an iPod's disk reports.
fn software_of_disk(kind: &Kind, revision: &str) -> &'static str {
    if revision != "1.62" {
        return "";
    }
    let generation = &kind.generation;
    match kind.device.as_str() {
        "iPod classic" if generation.contains("120 GB") => "2.0.1",
        "iPod classic" if generation.contains("7th") => "2.0.4",
        "iPod classic" if generation.contains("6th") => "1.1.2",
        "iPod" if generation.contains("5th") => "1.3",
        _ => "",
    }
}

#[derive(Default)]
struct Kind {
    device: String,
    generation: String,
    colour: String,
}

impl Kind {
    fn new(device: &str, generation: &str, colour: &str) -> Self {
        Self {
            device: device.to_owned(),
            generation: generation.to_owned(),
            colour: colour.to_owned(),
        }
    }
}

/// Works out the type, generation and colour from the surest clue there is.
fn infer_kind(clues: &Clues, about: &str, model_number: &str, serial: &str, board: &str) -> Kind {
    let by_serial = kind_of_serial(serial);
    let colour = by_serial.colour.as_str();

    let number = model_number.to_uppercase();
    for (starts, device, generation) in MODEL_STARTS {
        if starts.iter().any(|start| number.starts_with(start)) {
            return Kind::new(device, generation, colour);
        }
    }
    if !by_serial.device.is_empty() {
        return by_serial;
    }

    let model = text(clues.model.as_ref());
    let usb = usb_product(text(clues.usb_product.as_ref()));
    let said = format!(
        "{} {model} {board} {model_number} {about}",
        text(clues.name.as_ref())
    );
    let device = device_type(&said, usb.map(|(device, _)| device));
    if let Some(name) = beside(PRODUCTS, &model_number.to_lowercase()) {
        return Kind::new(device, name, colour);
    }
    let by_chip = [serial, text(clues.udid.as_ref())]
        .into_iter()
        .find_map(|id| generation_of_chip(id, device));
    if let Some(generation) = by_chip {
        return Kind::new(device, generation, colour);
    }
    if let Some((device, generation)) = usb {
        return Kind::new(device, generation, colour);
    }
    // Windows calls them these when it knows nothing more.
    let is_vague = ["Apple iPod USB Device", "Apple iPhone", "Apple iPad"]
        .iter()
        .any(|vague| model.eq_ignore_ascii_case(vague));
    let generation = if is_vague || is_blank(model) {
        ""
    } else {
        model
    };
    Kind::new(device, generation, colour)
}

/// The type of a device that something says this much about.
fn device_type(said: &str, usb: Option<&'static str>) -> &'static str {
    const WORDS: [(&str, &str); 8] = [
        ("iphone", "iPhone"),
        ("ipad", "iPad"),
        ("touch", "iPod touch"),
        ("nano", "iPod nano"),
        ("shuffle", "iPod shuffle"),
        ("mini", "iPod mini"),
        ("classic", "iPod classic"),
        ("video", "iPod classic"),
    ];
    let said = said.to_lowercase();
    let named = WORDS.iter().find(|(word, _)| said.contains(word));
    named.map(|row| row.1).or(usb).unwrap_or("iPod")
}

fn usb_product(id: &str) -> Option<(&'static str, &'static str)> {
    let id = id.trim().to_uppercase();
    let row = USB_PRODUCTS.iter().find(|row| row.0 == id)?;
    Some((row.1, row.2))
}

fn kind_of_serial(serial: &str) -> Kind {
    let serial = serial.trim().to_uppercase();
    let ends_so = |table: &[(&str, &str, &str, &str)]| {
        let row = table.iter().find(|row| serial.ends_with(row.0))?;
        Some(Kind::new(row.1, row.2, row.3))
    };
    let of_twelve = (serial.chars().count() == 12).then_some(SERIAL_ENDS_OF_4);
    of_twelve
        .and_then(ends_so)
        .or_else(|| ends_so(SERIAL_ENDS_OF_3))
        .unwrap_or_default()
}

/// The identifiers of newer devices start with the number of their chip.
fn generation_of_chip(id: &str, device: &str) -> Option<&'static str> {
    let id = id.replace('-', "").trim().to_uppercase();
    let chip = id.get(..8).filter(|_| id.chars().count() >= 20)?;
    match device {
        "iPhone" => beside(IPHONE_CHIPS, chip),
        "iPad" => beside(IPAD_CHIPS, chip),
        "iPod touch" if chip == "00008010" => Some("7th generation"),
        _ => None,
    }
}

fn starts_with_any(table: &[(&[&str], &'static str)], text: &str) -> &'static str {
    let row = table
        .iter()
        .find(|(starts, _)| starts.iter().any(|start| text.starts_with(start)));
    row.map_or("", |row| row.1)
}

/// The name of the colour a device reports. One nobody has named is left as it is.
fn colour_name(raw: &str, model_number: &str) -> String {
    let raw = raw.trim();
    if raw.starts_with('#') {
        let named = beside(SHADES, &raw.to_lowercase());
        return named.unwrap_or(raw).to_owned();
    }
    let model = model_number.trim().to_lowercase();
    let is_for = |product: &&str| match product.strip_suffix('*') {
        Some(start) => model.starts_with(start),
        None => model == **product,
    };
    let names = NUMBERED_COLOURS
        .iter()
        .find(|(products, _)| products.iter().any(is_for));
    let named = names.and_then(|(_, names)| beside(names, raw));
    named.unwrap_or(raw).to_owned()
}

/// The picture of a device, among those the shell brings.
fn icon_path(hardware: &Hardware) -> String {
    let device = hardware.device_type.to_lowercase();
    if device.contains("iphone") {
        return Appearance::of(hardware).pick(IPHONES);
    }
    if device.contains("ipad") {
        let appearance = Appearance::of(hardware);
        let looks = [("pro", IPAD_PROS), ("mini", IPAD_MINIS), ("air", IPAD_AIRS)]
            .into_iter()
            .find(|(family, _)| appearance.names.contains(family))
            .map_or(IPADS, |family| family.1);
        return appearance.pick(looks);
    }
    let generation = hardware.generation.chars().find(char::is_ascii_digit);
    ipod_icon(&device, generation, ipod_colour(&hardware.color))
}

fn ipod_icon(device: &str, generation: Option<char>, colour: &str) -> String {
    let is_black = colour == "Black";
    let one_of = |known: &str, otherwise: char| {
        let known = generation.filter(|generation| known.contains(*generation));
        known.unwrap_or(otherwise)
    };
    let classic = |name: &str, black: &str, other: &str| {
        format!(
            "ipod/Classic/{name}-{}.png",
            if is_black { black } else { other }
        )
    };
    if device.contains("touch") {
        let name = match generation {
            Some('7') => "-7-2".to_owned(),
            Some('6') => "-6-dadcdb".to_owned(),
            Some('5') => format!("-5-{}", colour.to_lowercase()),
            Some('4') if colour == "White" => "-4-white".to_owned(),
            Some('4') => "-4-black".to_owned(),
            Some('2') => "-2".to_owned(),
            _ => String::new(),
        };
        return format!("ipod/Touch/ipod-touch{name}.png");
    }
    if device.contains("mini") {
        return format!("ipod/Mini/iPodMini{}-{colour}.png", one_of("12", '1'));
    }
    if device.contains("shuffle") {
        return if generation == Some('1') {
            "ipod/Shuffle/iPodShuffle1-White.png".to_owned()
        } else {
            let generation = one_of("234", '2');
            format!("ipod/Shuffle/iPodShuffle{generation}-{colour}.png")
        };
    }
    if device.contains("nano") {
        return format!("ipod/Nano/iPodNano{}-{colour}.png", one_of("1234567", '4'));
    }
    if device.contains("classic") {
        return classic("iPod6-7", "Black", "Silver");
    }
    if device.contains("photo") {
        return classic("iPod4-color", "BlackRed", "White");
    }
    match generation {
        Some('5') => classic("iPod5", "Black", "White"),
        Some('4') => classic("iPod4", "BlackRed", "White"),
        Some('3') => "ipod/Classic/iPod3.png".to_owned(),
        Some('1' | '2') => "ipod/Classic/iPod1-2.png".to_owned(),
        _ => "iPodGeneric.png".to_owned(),
    }
}

/// The colour as the pictures of iPods are named.
fn ipod_colour(colour: &str) -> &'static str {
    const NAMES: [(&str, &str); 13] = [
        ("space", "SpaceGray"),
        ("dark", "DarkGray"),
        ("graphite", "DarkGray"),
        ("black", "Black"),
        ("white", "White"),
        ("blue", "Blue"),
        ("green", "Green"),
        ("pink", "Pink"),
        ("purple", "Purple"),
        ("red", "Red"),
        ("orange", "Orange"),
        ("yellow", "Yellow"),
        ("gold", "Gold"),
    ];
    let colour = colour.to_lowercase();
    let named = NAMES.iter().find(|(word, _)| colour.contains(word));
    named.map_or("Silver", |row| row.1)
}

/// What the picture of an iPhone or iPad goes by.
struct Appearance {
    names: String,
    colour: String,
}

impl Appearance {
    fn of(hardware: &Hardware) -> Self {
        let Hardware {
            model_number,
            generation,
            board_name,
            color,
            ..
        } = hardware;
        Self {
            names: format!("{model_number} {generation} {board_name}").to_lowercase(),
            colour: color.to_lowercase(),
        }
    }

    /// Whether the device is called this. Identifiers after `=` are compared whole: `ipad8,11` is
    /// another device than `ipad8,1`.
    fn is_called(&self, name: &str) -> bool {
        name.split('+').all(|part| match part.strip_prefix('=') {
            Some(whole) => self
                .names
                .split([' ', '(', ')', ';', '\t'])
                .any(|word| word == whole),
            None => self.names.contains(part),
        })
    }

    fn pick(&self, looks: &[Look]) -> String {
        let look = looks
            .iter()
            .find(|look| look.names.is_empty() || look.names.iter().any(|n| self.is_called(n)));
        // Every list ends with a picture for the rest.
        let Some(look) = look else {
            return String::new();
        };
        let shade = look
            .shades
            .iter()
            .find(|(words, _)| words.iter().any(|word| self.colour.contains(word)))
            .map_or(look.other, |shade| shade.1);
        let has_sim = ["cellular", "wwan", "3g"]
            .iter()
            .any(|word| self.names.contains(word));
        let (conn, link) = if has_sim {
            ("wwan", "3g")
        } else {
            ("wifi", "wifi")
        };
        look.path
            .replace("{shade}", shade)
            .replace("{conn}", conn)
            .replace("{link3g}", link)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn clues(facts: &serde_json::Value) -> Clues {
        serde_json::from_value(facts.clone()).expect("clues")
    }

    #[track_caller]
    fn check(facts: &serde_json::Value, device: &str, generation: &str, colour: &str, icon: &str) {
        let hardware = identify(&clues(facts));
        let found = (
            hardware.device_type.as_str(),
            hardware.generation.as_str(),
            hardware.color.as_str(),
            hardware.icon_path.as_str(),
        );
        assert_eq!(found, (device, generation, colour, icon));
    }

    #[test]
    fn an_ipod_with_empty_files_goes_by_its_serial_number() {
        let facts = serde_json::json!({
            "name": "My iPod", "model": "Apple iPod USB Device", "usbProduct": "1261",
            "serial": "8K8400352C5", "diskRevision": "1.62",
        });
        check(
            &facts,
            "iPod classic",
            "6th generation (120 GB)",
            "Silver",
            "ipod/Classic/iPod6-7-Silver.png",
        );
        assert_eq!(identify(&clues(&facts)).software_version, "2.0.1");
    }

    #[test]
    fn an_ipods_own_files_come_first() {
        let about = "ModelNumStr: xA446\npszSerialNumber: 9C123\nvisibleBuildID: 0x01308000 (1.3)";
        let hardware = identify_with(&Clues::default(), about, "");
        assert_eq!(hardware.model_number, "MA446");
        assert_eq!(hardware.generation, "5th generation (Video)");
        assert_eq!(hardware.color, "Black");
        assert_eq!(hardware.software_version, "1.3");
        assert_eq!(hardware.serial_number, "9C123");
        assert_eq!(read_build("0x02418000"), "2.4.1");
        assert_eq!(read_build("24D60"), "24D60");
    }

    #[test]
    fn phones_and_tablets_go_by_what_they_report() {
        check(
            &serde_json::json!({
                "name": "My iPhone", "model": "Apple iPhone", "usbProduct": "12A8",
                "serial": "F2L123456789", "firmware": "18.1", "modelNumber": "iPhone15,2",
            }),
            "iPhone",
            "iPhone 14 Pro",
            "",
            "iphone/Pro/iphone-14-pro-1.png",
        );
        check(
            &serde_json::json!({ "name": "iPad Air", "model": "Apple iPad", "usbProduct": "12AB" }),
            "iPad",
            "",
            "",
            "ipad/Standard/ipad.png",
        );
        check(
            &serde_json::json!({
                "name": "My iPad", "model": "iPad", "usbProduct": "12AB", "serial": "DMPC12345678",
                "modelNumber": "iPad8,11", "udid": "00008027-0011223344556677", "colour": "2",
                "hardwareModel": "J420AP",
            }),
            "iPad",
            "iPad Pro 12.9-inch (4th generation) (Wi-Fi)",
            "Silver",
            "ipad/Pro/ipad-pro-12point9-2.png",
        );
        check(
            &serde_json::json!({ "name": "iPad Air", "model": "iPad", "modelNumber": "iPad13,1", "colour": "5" }),
            "iPad",
            "iPad Air (4th generation) (Wi-Fi)",
            "Sky Blue",
            "ipad/Air/ipad-air4-5.png",
        );
    }

    #[test]
    fn phones_can_go_by_their_chip_or_serial_number() {
        for (serial, generation, colour, icon) in [
            (
                "00008160000C68DA1420000A",
                "iPhone Duo",
                "",
                "iphone/Standard/iphone-duo-2.png",
            ),
            (
                "00008130-001234567890001E",
                "iPhone 15 Pro",
                "",
                "iphone/Pro/iphone-15-pro-1.png",
            ),
            (
                "C39ZN123N735",
                "iPhone 11",
                "Black",
                "iphone/Standard/iphone-11-1.png",
            ),
        ] {
            let facts = serde_json::json!({
                "name": "iPhone", "model": "Apple iPhone", "usbProduct": "12A8", "serial": serial,
            });
            check(&facts, "iPhone", generation, colour, icon);
        }
    }

    #[test]
    fn a_type_is_found_in_what_is_said() {
        for (said, usb, device) in [
            ("My iPod iPod Classic", None, "iPod classic"),
            ("iPod nano", None, "iPod nano"),
            ("iPod shuffle", None, "iPod shuffle"),
            ("Somebody's iPad", Some("iPhone"), "iPad"),
            ("Music", Some("iPod touch"), "iPod touch"),
            ("Music", None, "iPod"),
        ] {
            assert_eq!(device_type(said, usb), device);
        }
    }
}
