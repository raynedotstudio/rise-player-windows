use super::*;
use crate::Panel;

/// The pixels that the page has been given.
fn on_page(performer: &Performer) -> Vec<u32> {
    performer.easel.page().expect("a picture").pixels
}

fn size(width: f32, height: f32, scale: f32) -> Size {
    Size {
        width,
        height,
        scale,
    }
}

/// Computers that only run tests can be without any OpenGL, which other systems need for it.
fn has_milkdrop() -> bool {
    cfg!(windows) || rise_milk::gl::Card::open().is_ok()
}

#[test]
fn a_preset_reaches_the_page() {
    if !has_milkdrop() {
        return;
    }
    let surface = Surface::for_tests();
    let file = std::env::temp_dir().join(format!("rise-visual-{}.milk", std::process::id()));
    std::fs::write(&file, "ob_size=0.1\nob_r=1\nob_a=1").expect("written");
    for is_transparent in [false, true] {
        let mut performer = Performer::new(surface.stage());
        performer.size = size(640.0, 400.0, 1.0);
        performer.change(Changes {
            effect: Some(CUSTOM.to_owned()),
            preset: Some(file.to_string_lossy().into_owned()),
            transparent_background: Some(is_transparent),
            ..Changes::default()
        });
        performer.light = 1.0;
        for _ in 0..30 {
            performer.draw_preset(1.0 / 60.0).expect("drawn");
        }
        let pixels = on_page(&performer);
        let lit = pixels.iter().filter(|p| **p & 0xFF_FFFF != 0).count();
        let solid = pixels.iter().filter(|p| **p >> 24 == 0xFF).count();
        assert!(lit > 5000, "{lit} pixels are lit");
        assert_eq!(solid == pixels.len(), !is_transparent);
    }
    let _ = std::fs::remove_file(file);
}

/// What the graphics card does to a picture is what `rise-core` and `Tint` say of each pixel.
#[test]
fn pictures_are_finished_as_each_pixel_would_be() {
    let surface = Surface::for_tests();
    let mut performer = Performer::new(surface.stage());
    let palette = [0xFF_4000, 0x20_80FF, 0xF0_F0A0];
    let tint = Tint::new(&palette).expect("a tint");
    let (width, height) = (64, 64);
    // Colours that the table of the tint has as they are, so that nothing is between two.
    let colour = |n: u32| {
        let part = |k: u32| (n * k % 8) * 33 + (n * k % 8) / 2;
        part(1) << 16 | part(3) << 8 | part(5)
    };
    let before: Vec<u32> = (0..width * height).map(colour).collect();
    let now: Vec<u32> = (0..width * height).map(|n| colour(n / 7)).collect();
    let near = |one: u32, other: u32, most: u8| {
        let pairs = one.to_le_bytes().into_iter().zip(other.to_le_bytes());
        pairs.into_iter().all(|(a, b)| a.abs_diff(b) <= most)
    };
    for backdrop in [Backdrop::Black, Backdrop::ByBrightness, Backdrop::Own] {
        for (part, is_tinted, is_upside_down) in
            [(1.0, false, false), (1.0, true, true), (0.25, false, true)]
        {
            let easel = &mut performer.easel;
            easel.set_tint(Tint::new(&palette));
            easel.fit((width, height), (width, height)).expect("fits");
            easel.put((width, height), &before, true).expect("put");
            easel.put((width, height), &now, true).expect("put");
            let look = Look {
                part,
                brightness: 1.0,
                backdrop,
                is_tinted,
                is_upside_down,
            };
            easel.draw(&look).expect("drawn");
            let seen = on_page(&performer);
            for n in 0..width * height {
                let from = if is_upside_down {
                    (height - 1 - n / width) * width + n % width
                } else {
                    n
                } as usize;
                let between = u32::from_le_bytes(std::array::from_fn(|byte| {
                    let [a, b] = [before[from], now[from]].map(|p| p.to_le_bytes()[byte]);
                    (f32::from(a) + (f32::from(b) - f32::from(a)) * part).round() as u8
                }));
                let coloured = if is_tinted && backdrop != Backdrop::Own {
                    tint.apply(between)
                } else {
                    between
                };
                let wanted = match backdrop {
                    Backdrop::Black => coloured | 0xFF00_0000,
                    Backdrop::ByBrightness => rise_core::visualiser::see_through(coloured),
                    Backdrop::Own => coloured,
                };
                // The table has steps, and the graphics card what is between them.
                let most = if is_tinted { 12 } else { 2 };
                assert!(
                    near(seen[n as usize], wanted, most),
                    "{:08X} for {wanted:08X}, {look:?}",
                    seen[n as usize]
                );
            }
        }
    }
}

#[test]
#[cfg_attr(not(windows), ignore = "the shell blurs what is behind its panels")]
fn the_picture_is_blurred_behind_a_panel() {
    let surface = Surface::for_tests();
    let mut performer = Performer::new(surface.stage());
    performer.size = size(640.0, 360.0, 1.0);
    performer.change(Changes {
        effect: Some("Bars".to_owned()),
        is_playing: Some(true),
        panels: Some(vec![Panel {
            x: 0.0,
            y: 0.0,
            width: 320.0,
            height: 360.0,
            radius: 8.0,
            strength: 1.0,
        }]),
        ..Changes::default()
    });
    performer.draw_frame(0.016).expect("drawn");
    // One side white and the other black, line by line.
    let pixels: Vec<u32> = (0..WIDTH * HEIGHT)
        .map(|n| if n % 2 == 0 { 0xFFFF_FFFF } else { 0xFF00_0000 })
        .collect();
    performer.light = 1.0;
    let easel = &mut performer.easel;
    easel.put(EFFECT, &pixels, false).expect("put");
    let look = Look {
        part: 1.0,
        brightness: 1.0,
        backdrop: Backdrop::Black,
        is_tinted: false,
        is_upside_down: false,
    };
    easel.draw(&look).expect("drawn");
    easel.draw_panels(performer.size, false).expect("drawn");
    let pixels = on_page(&performer);
    assert_eq!(pixels.len(), 640 * 360);
    let row = &pixels[180 * 640..181 * 640];
    assert!(
        (row[100] & 0xFF).abs_diff(row[101] & 0xFF) < 8,
        "not blurred"
    );
    assert!((row[500] & 0xFF).abs_diff(row[501] & 0xFF) > 200, "blurred");
}

#[test]
fn it_fades_out_once_nothing_plays() {
    let surface = Surface::for_tests();
    // A preset that shows without any sound.
    let file = std::env::temp_dir().join(format!("rise-fade-{}.milk", std::process::id()));
    std::fs::write(&file, "ob_size=0.1\nob_b=1\nob_a=1").expect("written");
    for (effect, is_transparent) in [("Ambience", false), ("Ambience", true), (CUSTOM, false)] {
        if effect == CUSTOM && !has_milkdrop() {
            continue;
        }
        let nothing = if is_transparent { 0 } else { 0xFF00_0000 };
        let mut performer = Performer::new(surface.stage());
        performer.size = size(640.0, 400.0, 1.0);
        let play = |performer: &mut Performer, is_playing| {
            performer.change(Changes {
                effect: Some(effect.to_owned()),
                preset: Some(file.to_string_lossy().into_owned()),
                transparent_background: Some(is_transparent),
                is_playing: Some(is_playing),
                is_shown: Some(true),
                ..Changes::default()
            });
        };
        let lit = |performer: &Performer| {
            on_page(performer)
                .iter()
                .map(|p| u64::from(p >> 8 & 0xFF) + u64::from(p & 0xFF))
                .sum::<u64>()
        };
        // Chosen before anything plays, the page is empty.
        play(&mut performer, false);
        performer.draw_frame(0.016).expect("drawn");
        assert!(performer.rests());
        assert!(on_page(&performer).iter().all(|p| *p == nothing));

        for _ in 0..2 {
            play(&mut performer, true);
            for _ in 0..90 {
                performer.draw_frame(0.016).expect("drawn");
                assert!(!performer.rests());
            }
            let playing = lit(&performer);
            assert!(playing > 0, "{effect} draws nothing");
            play(&mut performer, false);
            let mut frames = 0;
            while !performer.rests() {
                performer.draw_frame(0.016).expect("drawn");
                frames += 1;
                if frames == 75 {
                    let fading = lit(&performer);
                    assert!(fading > 0 && fading < playing, "{fading} of {playing}");
                }
            }
            assert!((90..100).contains(&frames), "{frames} frames");
            assert!(on_page(&performer).iter().all(|p| *p == nothing));
        }
    }
    let _ = std::fs::remove_file(file);
}

#[test]
fn pictures_are_due_by_time_and_not_by_frame() {
    let surface = Surface::for_tests();
    for (frames, speed, wanted) in [(60, 100.0, 30), (240, 100.0, 30), (60, 50.0, 15)] {
        let mut performer = Performer::new(surface.stage());
        performer.tweaks.speed = speed;
        let seconds = 1.0 / frames as f32;
        let steps: u32 = (0..frames).map(|_| performer.steps(seconds, false)).sum();
        assert!(steps.abs_diff(wanted) <= 1, "{steps} for {wanted}");
    }
}

#[test]
fn there_is_a_picture_of_each_kind() {
    for effect in ["Bars", "Ambience", "Alchemy", "Plenoptic", CUSTOM] {
        if effect == CUSTOM && !has_milkdrop() {
            continue;
        }
        let subject = Subject {
            effect: effect.to_owned(),
            ..Subject::default()
        };
        let picture = picture(&subject).expect(effect);
        assert_eq!(
            picture.pixels.len(),
            (picture.width * picture.height) as usize
        );
        assert!(contrast(&picture.pixels) > 1.0, "{effect} shows nothing");
    }
}

#[test]
fn presets_have_the_shape_of_the_page() {
    assert_eq!(preset_size(size(1600.0, 900.0, 1.0), true, 1.0), (640, 360));
    assert_eq!(preset_size(size(800.0, 600.0, 1.0), false, 1.0), (800, 600));
    assert_eq!(
        preset_size(size(1920.0, 1080.0, 2.0), false, 1.0),
        (1280, 720)
    );
    assert_eq!(preset_size(size(10.0, 10.0, 1.0), false, 1.0), (64, 64));
}
