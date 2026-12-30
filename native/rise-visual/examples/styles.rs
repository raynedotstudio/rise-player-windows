//! Writes a picture of each style of Magnetosphere, as `<width>x<height>-<style>.bgra`:
//! `cargo run -p rise-visual --example styles -- <VisualizerService> <folder> [styles]`.

use rise_visual::{picture, Subject};

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let mut arguments = std::env::args().skip(1);
    let (Some(preset), Some(folder)) = (arguments.next(), arguments.next()) else {
        return Err("Say where VisualizerService is, and where the pictures go.".into());
    };
    // Some of them, when given, such as `4 5 6`.
    let mut styles: Vec<u32> = arguments.filter_map(|n| n.parse().ok()).collect();
    if styles.is_empty() {
        styles.extend(0..20);
    }
    for style in styles {
        let subject = Subject {
            effect: "Custom".into(),
            preset: preset.clone(),
            style: Some(style),
            ..Subject::default()
        };
        let drawn = picture(&subject)?;
        let bytes: Vec<u8> = drawn.pixels.iter().flat_map(|p| p.to_le_bytes()).collect();
        let name = format!("{}x{}-{style:02}.bgra", drawn.width, drawn.height);
        std::fs::write(std::path::Path::new(&folder).join(name), bytes)?;
    }
    Ok(())
}
