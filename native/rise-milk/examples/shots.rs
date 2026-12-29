//! Draws all presets of a folder off-screen to made up music, and writes a picture of each:
//! `cargo run --release -p rise-milk --example shots -- <presets> <pictures> [part of a name] [seconds]`.

#[cfg(windows)]
fn main() -> Result<(), Box<dyn std::error::Error>> {
    windows_only::main()
}

#[cfg(not(windows))]
fn main() {
    println!("There is only a renderer for Windows so far.");
}

#[cfg(windows)]
mod windows_only {
    use rise_eel::Sound;
    use rise_milk::{Preset, Renderer};
    use std::error::Error;
    use std::f32::consts::TAU;
    use std::path::{Path, PathBuf};
    use std::time::Instant;
    use windows::Win32::Graphics::Direct3D::{
        D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
    };
    use windows::Win32::Graphics::Direct3D11::*;
    use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC};

    const WIDTH: u32 = 960;
    const HEIGHT: u32 = 540;
    const FPS: u32 = 60;
    const SECONDS: u32 = 4;
    /// What is there before each preset. Some only change what they find.
    const BEFORE: &str =
        "nWaveMode=0\nwave_a=1\nfDecay=0.98\nzoom=1.02\nper_frame_1=wave_r=sin(time);";
    const RATE: f32 = 44_100.0;

    pub(super) fn main() -> Result<(), Box<dyn Error>> {
        let mut arguments = std::env::args_os().skip(1).map(PathBuf::from);
        let (Some(presets), Some(pictures)) = (arguments.next(), arguments.next()) else {
            return Err("Say where the presets are, and where the pictures go.".into());
        };
        let wanted = arguments.next().unwrap_or_default();
        let wanted = wanted.to_string_lossy();
        let seconds = arguments.next().unwrap_or_default();
        let seconds = seconds.to_string_lossy().parse().unwrap_or(SECONDS);
        std::fs::create_dir_all(&pictures)?;
        let mut files: Vec<PathBuf> = std::fs::read_dir(presets)?
            .filter_map(|entry| entry.ok().map(|entry| entry.path()))
            .filter(|path| path.extension().is_some_and(|end| end == "milk"))
            .filter(|path| path.to_string_lossy().contains(&*wanted))
            .collect();
        files.sort();
        let screen = Screen::new()?;
        for file in &files {
            show(&screen, file, &pictures, seconds)?;
        }
        Ok(())
    }

    fn show(
        screen: &Screen,
        file: &Path,
        pictures: &Path,
        seconds: u32,
    ) -> Result<(), Box<dyn Error>> {
        let name = file.file_stem().unwrap_or_default().to_string_lossy();
        let text = String::from_utf8_lossy(&std::fs::read(file)?).into_owned();
        let mut renderer = Renderer::new(&screen.device)?;
        let mut music = Music::default();
        renderer.load(Preset::read(BEFORE));
        for _ in 0..FPS {
            renderer.draw(
                music.next(),
                1.0 / FPS as f32,
                &screen.target,
                WIDTH,
                HEIGHT,
            )?;
        }
        let start = Instant::now();
        renderer.load(Preset::read(&text));
        let load = start.elapsed();
        let (mut busy, mut worst, mut whole) = (0.0, 0.0_f32, 0.0);
        let mut before = Vec::new();
        let frames = seconds * FPS;
        for frame in 0..frames {
            let sound = music.next();
            let start = Instant::now();
            renderer.draw(sound, 1.0 / FPS as f32, &screen.target, WIDTH, HEIGHT)?;
            let spent = start.elapsed().as_secs_f32() * 1000.0;
            // Wait for the graphics card, so that its time is not taken for ours.
            let picture = screen.read(if frame + 2 < frames { 1 } else { HEIGHT })?;
            whole += start.elapsed().as_secs_f32() * 1000.0;
            busy += spent;
            if frame > 5 {
                worst = worst.max(spent);
            }
            if frame + 2 == frames {
                before = picture;
            } else if frame + 1 == frames {
                let light = mean(picture.iter().map(|part| f32::from(*part)));
                let change = mean(
                    picture
                        .iter()
                        .zip(&before)
                        .map(|(now, before)| f32::from(now.abs_diff(*before))),
                );
                write_picture(&pictures.join(format!("{name}.bmp")), &picture)?;
                println!(
                    "{:5.2} ms (at most {worst:5.2}, with the card {:5.2}), load {:4} ms, light \
                     {light:5.1}, change {change:5.2}  {name}",
                    busy / frames as f32,
                    whole / frames as f32,
                    load.as_millis(),
                );
            }
        }
        for problem in renderer.problems() {
            println!("    {}", problem.replace('\n', "\n    "));
        }
        Ok(())
    }

    fn mean(parts: impl Iterator<Item = f32>) -> f32 {
        parts.sum::<f32>() / (WIDTH * HEIGHT * 3) as f32
    }

    /// A kick, a bass line, hats and a melody.
    #[derive(Default)]
    struct Music {
        samples: u64,
        random: u32,
        sound: Sound,
    }

    impl Music {
        fn next(&mut self) -> &Sound {
            let first = self.samples;
            for n in 0..576 {
                let (middle, side) = self.sample((first + n) as f32 / RATE);
                for (channel, side) in [side, -side].into_iter().enumerate() {
                    // The renderer makes its own spectrum, as `MilkDrop` does.
                    self.sound.waveform[channel][n as usize] = (middle + side).clamp(-1.0, 1.0);
                }
            }
            self.samples += u64::from(RATE as u32 / FPS);
            &self.sound
        }

        /// What both channels have, and what they do not.
        fn sample(&mut self, time: f32) -> (f32, f32) {
            const BASS: [f32; 8] = [55.0, 55.0, 65.4, 55.0, 82.4, 55.0, 73.4, 49.0];
            const MELODY: [f32; 8] = [440.0, 523.3, 659.3, 587.3, 440.0, 784.0, 659.3, 392.0];
            let beat = time % 0.5;
            let pitch = 45.0 * beat + 6.0 * (1.0 - (-beat * 30.0).exp());
            let kick = (pitch * TAU).sin() * (-beat * 9.0).exp() * 0.55;
            let half = time % 0.25;
            let step = (time * 4.0) as usize % 8;
            let phase = (time * BASS[step]).fract();
            let bass = (phase * 2.0 - 1.0) * (-half * 3.0).exp() * 0.16;
            self.random = self
                .random
                .wrapping_mul(1_664_525)
                .wrapping_add(1_013_904_223);
            let noise = (self.random >> 16) as f32 / 32_768.0 - 1.0;
            let hat = noise * (-((time + 0.125) % 0.25) * 40.0).exp() * 0.2;
            let note = MELODY[(time * 2.0) as usize % 8];
            let melody = |detune: f32| (time * note * detune * TAU).sin() * 0.12;
            let (left, right) = (melody(1.0), melody(1.006));
            (kick + bass + (left + right) / 2.0, hat * 0.4 + left - right)
        }
    }

    struct Screen {
        device: ID3D11Device,
        context: ID3D11DeviceContext,
        target: ID3D11RenderTargetView,
        texture: ID3D11Texture2D,
        copy: ID3D11Texture2D,
    }

    impl Screen {
        fn new() -> Result<Self, Box<dyn Error>> {
            let (device, context) = device(D3D_DRIVER_TYPE_HARDWARE).or_else(|_| {
                println!("There is no graphics card: drawing without one.");
                device(D3D_DRIVER_TYPE_WARP)
            })?;
            let mut description = D3D11_TEXTURE2D_DESC {
                Width: WIDTH,
                Height: HEIGHT,
                MipLevels: 1,
                ArraySize: 1,
                Format: DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Usage: D3D11_USAGE_DEFAULT,
                BindFlags: D3D11_BIND_RENDER_TARGET.0 as u32,
                ..Default::default()
            };
            let (mut texture, mut target, mut copy) = (None, None, None);
            // SAFETY: Reads the descriptions, and writes the objects, all of the same device.
            unsafe {
                device.CreateTexture2D(&description, None, Some(&mut texture))?;
                let texture = texture.as_ref().ok_or("There is no texture.")?;
                device.CreateRenderTargetView(texture, None, Some(&mut target))?;
                description.Usage = D3D11_USAGE_STAGING;
                description.BindFlags = 0;
                description.CPUAccessFlags = D3D11_CPU_ACCESS_READ.0 as u32;
                device.CreateTexture2D(&description, None, Some(&mut copy))?;
            }
            Ok(Self {
                device,
                context,
                target: target.ok_or("There is no target.")?,
                texture: texture.ok_or("There is no texture.")?,
                copy: copy.ok_or("There is no texture.")?,
            })
        }

        /// The colours of the first rows.
        fn read(&self, rows: u32) -> windows::core::Result<Vec<u8>> {
            let mut colours = Vec::with_capacity((WIDTH * rows * 3) as usize);
            let part = D3D11_BOX {
                right: WIDTH,
                bottom: rows,
                back: 1,
                ..Default::default()
            };
            let mut place = D3D11_MAPPED_SUBRESOURCE::default();
            // SAFETY: Both textures are alike, and the rows are read only while they are mapped.
            unsafe {
                self.context.CopySubresourceRegion(
                    &self.copy,
                    0,
                    0,
                    0,
                    0,
                    &self.texture,
                    0,
                    Some(&part),
                );
                self.context
                    .Map(&self.copy, 0, D3D11_MAP_READ, 0, Some(&mut place))?;
                for row in 0..rows {
                    let start = place
                        .pData
                        .cast::<u8>()
                        .add((row * place.RowPitch) as usize);
                    let row = std::slice::from_raw_parts(start, WIDTH as usize * 4);
                    colours.extend(row.chunks_exact(4).flat_map(|pixel| &pixel[..3]));
                }
                self.context.Unmap(&self.copy, 0);
            }
            Ok(colours)
        }
    }

    fn device(
        kind: D3D_DRIVER_TYPE,
    ) -> Result<(ID3D11Device, ID3D11DeviceContext), Box<dyn Error>> {
        let (mut device, mut context) = (None, None);
        // SAFETY: What is written to lives until the call is over.
        unsafe {
            D3D11CreateDevice(
                None,
                kind,
                None,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )?;
        }
        Ok((
            device.ok_or("There is no device.")?,
            context.ok_or("There is no context.")?,
        ))
    }

    /// Writes a bitmap file. It has the rows from the bottom up.
    fn write_picture(path: &Path, colours: &[u8]) -> std::io::Result<()> {
        const HEAD: u32 = 54;
        let mut file = Vec::with_capacity(colours.len() + HEAD as usize);
        file.extend(b"BM");
        for number in [HEAD + colours.len() as u32, 0, HEAD, 40, WIDTH, HEIGHT] {
            file.extend(number.to_le_bytes());
        }
        file.extend([1, 0, 24, 0]);
        file.extend([0; 24]);
        for row in colours.chunks_exact(WIDTH as usize * 3).rev() {
            file.extend(row);
        }
        std::fs::write(path, file)
    }
}
