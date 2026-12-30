//! Draws presets with Direct3D 11.

mod card;
pub(crate) mod compile;

use crate::renderer::Renderer;
pub use card::Card;
use windows::core::Result;
use windows::Win32::Graphics::Direct3D11::ID3D11Device;

impl Renderer<Card> {
    /// The renderer must stay on the thread that uses the device's immediate context.
    pub fn new(device: &ID3D11Device) -> Result<Self> {
        Self::on(Card::new(device)?)
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::preset::Preset;
    use rise_eel::Sound;
    use windows::Win32::Foundation::HMODULE;
    use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
    use windows::Win32::Graphics::Direct3D11::*;

    /// One without a graphics card, which not every computer that runs tests has.
    pub(crate) fn device() -> ID3D11Device {
        let mut device = None;
        // SAFETY: What is written to lives until the call is over.
        unsafe {
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_WARP,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG::default(),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                None,
            )
            .expect("a device");
        }
        device.expect("a device")
    }

    struct Screen {
        renderer: Renderer<Card>,
        card: Card,
        sound: Sound,
    }

    impl Screen {
        fn new() -> Self {
            let device = device();
            let mut sound = Sound::default();
            for channel in &mut sound.waveform {
                for (n, sample) in channel.iter_mut().enumerate() {
                    *sample = (n as f32 * 0.1).sin() * 0.5;
                }
            }
            Self {
                renderer: Renderer::<Card>::new(&device).expect("a renderer"),
                card: Card::new(&device).expect("a card"),
                sound,
            }
        }

        /// The colours after some pictures of this size.
        fn draw(&mut self, size: [u32; 2]) -> Vec<[u8; 4]> {
            let canvas = self.card.canvas(size).expect("a canvas");
            for _ in 0..4 {
                let (renderer, sound) = (&mut self.renderer, &self.sound);
                let [width, height] = size;
                renderer
                    .draw(sound, 1.0 / 60.0, &canvas.target, width, height)
                    .expect("a picture");
            }
            self.card.colours(&canvas).expect("its colours")
        }

        fn load(&mut self, preset: &str) {
            self.renderer.load(Preset::read(preset));
        }
    }

    const SIZE: [u32; 2] = [160, 90];

    fn is_all(colours: &[[u8; 4]], colour: [u8; 4]) -> bool {
        colours.iter().all(|is| {
            let mut parts = is.iter().zip(colour);
            parts.all(|(is, should)| is.abs_diff(should) < 3)
        })
    }

    #[test]
    fn waves_are_seen() {
        let mut screen = Screen::new();
        assert!(is_all(&screen.draw(SIZE), [0, 0, 0, 255]));
        screen.load("nWaveMode=0\nwave_r=1\nwave_g=0\nwave_b=0\nfWaveAlpha=1");
        let colours = screen.draw(SIZE);
        assert!(colours.iter().any(|[red, ..]| *red > 200));
        assert!(colours.iter().all(|[_, green, blue, _]| green | blue == 0));
        // Pictures of other sizes start with what was there.
        for size in [[1, 1], [90, 160], [300, 20]] {
            assert_eq!(screen.draw(size).len(), (size[0] * size[1]) as usize);
        }
    }

    #[test]
    fn there_is_something_to_change() {
        let mut screen = Screen::new();
        // It draws nothing of its own.
        let only_changes = "fWaveAlpha=0\nfDecay=1";
        screen.load(only_changes);
        assert!(is_all(&screen.draw(SIZE), [0, 0, 0, 255]));
        let mut screen = Screen::new();
        screen.load(only_changes);
        let canvas = screen.card.canvas(SIZE).expect("a canvas");
        let [width, height] = SIZE;
        let warmed = screen.renderer.warm_up(&canvas.target, width, height);
        warmed.expect("a picture");
        assert_eq!(screen.renderer.pictures(), 0);
        assert!(screen.draw(SIZE).iter().any(|[red, ..]| *red > 100));
    }

    #[test]
    fn shaders_get_their_numbers() {
        let mut screen = Screen::new();
        screen.load(
            "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nfWaveAlpha=0\n\
             per_frame_1=q5=0.5;\n\
             warp_1=`shader_body { ret = float3(q5, 0, 0.25); }\n\
             comp_1=`float own = 0.25;\n\
             comp_2=`shader_body {\n\
             comp_3=`ret = GetPixel(uv) + float3(0, texsize.x / 640, 0) + GetBlur1(uv)*own;\n\
             comp_4=`}",
        );
        assert_eq!(screen.renderer.problems(), [""; 0]);
        let colours = screen.draw(SIZE);
        let middle = colours[45 * 160 + 80];
        assert!(is_all(&[middle], [159, 64, 80, 255]), "{middle:?}");
    }

    #[test]
    fn broken_shaders_are_replaced() {
        let mut screen = Screen::new();
        screen.load(
            "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nwave_a=1\n\
             warp_1=`shader_body { ret = nothing; }\n\
             comp_1=`shader_body { ret = tex2D(sampler_main, uv).xyz + 0.2; }",
        );
        let problems = screen.renderer.problems();
        assert_eq!(problems.len(), 1);
        assert!(problems[0].contains("nothing"), "{problems:?}");
        assert!(screen.draw(SIZE).iter().all(|[red, ..]| *red >= 50));
    }
}
