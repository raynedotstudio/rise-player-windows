use super::*;

/// A preset with these effects in a list that keeps its image.
fn preset(effects: &[(i32, Vec<u8>)]) -> Vec<u8> {
    let mut file = b"Nullsoft AVS Preset 0.2\x1a\0".to_vec();
    for (number, settings) in effects {
        file.extend(entry(*number, settings));
    }
    file
}

fn open(effects: &[(i32, Vec<u8>)]) -> Avs {
    Avs::read(&preset(effects)).expect("it is a preset")
}

fn entry(number: i32, settings: &[u8]) -> Vec<u8> {
    let mut entry = number.to_le_bytes().to_vec();
    entry.extend((settings.len() as i32).to_le_bytes());
    entry.extend(settings);
    entry
}

fn ints(values: &[i32]) -> Vec<u8> {
    values
        .iter()
        .flat_map(|value| value.to_le_bytes())
        .collect()
}

fn text(text: &str) -> Vec<u8> {
    let mut bytes = ints(&[text.len() as i32 + 1]);
    bytes.extend(text.as_bytes());
    bytes.push(0);
    bytes
}

fn scope(point: &str, frame: &str, beat: &str, init: &str, colour: i32, lines: i32) -> Vec<u8> {
    let mut bytes = vec![1];
    for script in [point, frame, beat, init] {
        bytes.extend(text(script));
    }
    bytes.extend(ints(&[2, 1, colour, lines]));
    bytes
}

fn clear(colour: i32) -> (i32, Vec<u8>) {
    (25, ints(&[1, colour, 0, 0, 0]))
}

fn first_frame(effects: &[(i32, Vec<u8>)]) -> Vec<u32> {
    let mut avs = open(effects);
    avs.draw(&Sound::default(), 0.0, 32, 32).to_vec()
}

fn loud() -> Sound {
    let mut sound = Sound::default();
    for channel in 0..2 {
        for at in 0..Sound::SAMPLES {
            sound.waveform[channel][at] = (at as f32 * 0.1).sin();
            sound.spectrum[channel][at] = 1.0 - at as f32 / 576.0;
        }
    }
    sound
}

#[test]
fn only_presets_are_read() {
    assert!(Avs::read(b"").is_none());
    assert!(Avs::read(b"[preset00]\nfRating=3").is_none());
    assert!(Avs::read(b"Nullsoft AVS Preset 0.3\x1a\0").is_none());
    assert!(Avs::read(b"Nullsoft AVS Preset 0.1\x1a").is_some());
    assert!(Avs::read(&preset(&[])).is_some());
}

#[test]
fn it_can_go_to_another_thread() {
    fn is_send<T: Send>() {}
    is_send::<Avs>();
}

#[test]
fn colours_are_red_green_blue() {
    let image = first_frame(&[clear(0x00FF_8000)]);
    assert!(image.iter().all(|pixel| *pixel == 0x00FF_8000));
}

#[test]
fn a_fade_goes_down_to_black_and_stays() {
    let fade = (3, ints(&[16, 0]));
    let mut avs = open(&[(25, ints(&[1, 0x20_3040, 0, 0, 1])), fade]);
    let sound = Sound::default();
    assert_eq!(avs.draw(&sound, 0.0, 20, 20)[0], 0x10_2030);
    assert_eq!(avs.draw(&sound, 0.0, 20, 20)[0], 0x00_1020);
    for _ in 0..3 {
        avs.draw(&sound, 0.0, 20, 20);
    }
    assert_eq!(avs.draw(&sound, 0.0, 20, 20)[0], 0);
}

#[test]
fn a_scope_draws_where_its_script_says() {
    let dot = scope("x=0;y=0;red=1;green=0;blue=1", "", "", "n=1", 0xFFFFFF, 0);
    let image = first_frame(&[(36, dot)]);
    assert_eq!(image[16 * 32 + 16], 0x00FF_00FF);
    assert_eq!(image.iter().filter(|pixel| **pixel != 0).count(), 1);
    let line = scope("x=i*2-1;y=0", "", "", "n=2", 0xFFFFFF, 1);
    let image = first_frame(&[(36, line)]);
    assert_eq!(image.iter().filter(|pixel| **pixel != 0).count(), 31);
}

#[test]
fn a_list_adds_what_it_draws() {
    // Nothing comes in, and it goes out by adding.
    let mode = 1 | (4 ^ 1) << 16;
    let mut inner = vec![mode as u8 | 0x80];
    inner.extend(ints(&[mode]));
    inner.extend(entry(clear(0x10_1010).0, &clear(0x10_1010).1));
    let image = first_frame(&[clear(0x01_0203), (-2, inner)]);
    assert_eq!(image[0], 0x11_1213);
}

#[test]
fn a_list_can_be_on_at_beats_only() {
    let mode = 2 | 1 << 8 | 36 << 24;
    let mut inner = vec![mode as u8 | 0x80];
    inner.extend(ints(&[mode, 128, 128, 0, 0, 0, 0, 1, 1]));
    inner.extend(entry(25, &clear(0xFF).1));
    let mut avs = open(&[(-2, inner)]);
    assert_eq!(avs.draw(&Sound::default(), 0.0, 16, 16)[0], 0);
    assert_eq!(avs.draw(&loud(), 0.0, 16, 16)[0], 0xFF);
}

#[test]
fn unknown_effects_are_skipped() {
    let mut file = preset(&[]);
    file.extend(20000_i32.to_le_bytes());
    let mut name = b"Somebody: Something".to_vec();
    name.resize(32, 0);
    file.extend(name);
    file.extend(ints(&[8, 1, 2]));
    file.extend(entry(25, &clear(0x12_3456).1));
    let mut avs = Avs::read(&file).expect("it is a preset");
    assert_eq!(avs.draw(&Sound::default(), 0.0, 16, 16)[5], 0x12_3456);
}

#[test]
fn a_mirror_copies_the_left_half() {
    let dot = scope("x=-1;y=0", "", "", "n=1", 0xFFFFFF, 0);
    let image = first_frame(&[(36, dot), (26, ints(&[1, 4, 0, 0, 4]))]);
    assert!(image[16 * 32] > 0);
    assert_eq!(image[16 * 32 + 31], image[16 * 32]);
}

#[test]
fn a_movement_that_changes_nothing_keeps_the_image() {
    let dots = scope("x=i*2-1;y=sin(i*9)", "", "", "n=50", 0x12_3456, 0);
    let still = first_frame(&[(36, dots.clone())]);
    let mut script = vec![1];
    script.extend(text("x=x"));
    let mut movement = ints(&[32767]);
    movement.extend(script);
    movement.extend(ints(&[0, 0, 1, 0, 0]));
    let moved = first_frame(&[(36, dots), (15, movement)]);
    assert_eq!(still, moved);
}

#[test]
fn it_draws_in_every_size() {
    let all = every_effect();
    let mut avs = open(&all);
    let sound = loud();
    for (width, height) in [
        (0, 5),
        (1, 1),
        (7, 3),
        (3, 200),
        (161, 90),
        (90, 161),
        (400, 17),
        (64, 64),
    ] {
        for frame in 0..4 {
            let image = avs.draw(&sound, f64::from(frame), width, height);
            assert_eq!(image.len(), width * height);
            assert!(image.iter().all(|pixel| *pixel <= WHITE));
        }
    }
}

const WHITE: u32 = 0x00FF_FFFF;

/// One of each, with the settings that it starts with.
fn every_effect() -> Vec<(i32, Vec<u8>)> {
    (0..46).map(|number| (number, Vec::new())).collect()
}

/// Settings that no window of AVS would have let through.
#[test]
fn odd_settings_do_no_harm() {
    let sound = loud();
    let values = [i32::MIN, -1, 0, 1, 2, 3, 255, 32767, 1 << 24, i32::MAX];
    for number in 0..46 {
        for value in values {
            for count in [1, 2, 5, 40, 300_usize] {
                let mut avs = open(&[(number, ints(&vec![value; count]))]);
                for frame in 0..3 {
                    avs.draw(&sound, f64::from(frame), 37, 19);
                }
            }
        }
    }
}

#[test]
fn odd_values_from_scripts_do_no_harm() {
    let sound = loud();
    for value in ["1/0", "-1/0", "0/0", "1e300", "-1e300", "1e9", "-40000"] {
        let all = "x=v;y=v;d=v;r=v;red=v;green=v;blue=v;alpha=v;linesize=v;sizex=v;sizey=v;"
            .replace("=v", &format!("={value}"));
        let mut effects = Vec::new();
        for number in [35, 36, 42, 43, 45] {
            let mut bytes = vec![1];
            let scripts = if number == 42 { 3 } else { 4 };
            for _ in 0..scripts {
                bytes.extend(text(&all));
            }
            bytes.extend(ints(&[1, 1, 3, 3, 1, 1, 0, 0]));
            effects.push((number, bytes.clone()));
            // The same without wrapping, mixing and smoothing.
            let end = bytes.len() - 32;
            bytes.truncate(end);
            bytes.extend(ints(&[0, 0, 3, 3, 0, 0, 0, 0]));
            effects.push((number, bytes));
        }
        let mut avs = open(&effects);
        for frame in 0..3 {
            avs.draw(&sound, f64::from(frame), 40, 30);
        }
    }
}

/// Changes and cuts whole presets at random. What is drawn does not matter.
#[test]
fn damaged_files_do_no_harm() {
    let sound = loud();
    let mut random = Random::new();
    let mut good = every_effect();
    good.push((36, scope("x=i;y=v", "t=t+1", "t=0", "n=20", 0xFF, 1)));
    let good = preset(&good);
    for _ in 0..300 {
        let mut file = good.clone();
        for _ in 0..random.below(12) {
            let at = 25 + random.below(file.len() as i32 - 25) as usize;
            file[at] = random.next() as u8;
        }
        file.truncate(file.len() - random.below(file.len() as i32 / 2) as usize);
        if let Some(mut avs) = Avs::read(&file) {
            avs.draw(&sound, 0.0, 33, 21);
            avs.draw(&sound, 0.1, 21, 33);
        }
    }
}
