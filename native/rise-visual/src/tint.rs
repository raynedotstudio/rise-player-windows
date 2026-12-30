//! Gives presets the colours that the listener chose. They bring their own, which cannot be told
//! apart from the rest of what they do, so it is their finished picture that is changed: each pixel
//! stays as bright as it is, and different colours stay different.

/// How many steps of red, green and blue are told apart. The shader in `finish.rs` knows it too.
pub(crate) const STEPS: usize = 32;
/// Darker colours are made this bright, since how bright a pixel is comes from the picture.
const LEAST_BRIGHT: f32 = 0.8;
/// Colours darker than this are as good as black.
const BLACK: f32 = 0.12;

type Light = [f32; 3];

/// For each colour the one to have in its place, at full brightness.
#[derive(Debug)]
pub(crate) struct Tint(Vec<u32>);

fn brightest(colour: Light) -> f32 {
    colour[0].max(colour[1]).max(colour[2])
}

fn between(one: Light, other: Light, part: f32) -> Light {
    std::array::from_fn(|n| one[n] + (other[n] - one[n]) * part)
}

/// Where a colour is on the colour wheel, from 0 to 1.
fn hue([red, green, blue]: Light, most: f32, range: f32) -> f32 {
    if range <= 0.0 {
        return 0.0;
    }
    let sixths = if most == red {
        (green - blue) / range
    } else if most == green {
        (blue - red) / range + 2.0
    } else {
        (red - green) / range + 4.0
    };
    (sixths / 6.0).rem_euclid(1.0)
}

impl Tint {
    /// None without any colours, as `0xRRGGBB`.
    pub fn new(palette: &[u32]) -> Option<Self> {
        if palette.is_empty() {
            return None;
        }
        let mut colours: Vec<Light> = palette
            .iter()
            .map(|colour| [16, 8, 0].map(|shift| (colour >> shift & 0xFF) as f32 / 255.0))
            .filter(|colour| brightest(*colour) >= BLACK)
            .map(|colour| {
                let more = (LEAST_BRIGHT / brightest(colour)).max(1.0);
                colour.map(|part| part * more)
            })
            .collect();
        if colours.is_empty() {
            colours.push([LEAST_BRIGHT; 3]);
        }
        let light = |[red, green, blue]: &Light| red * 0.3 + green * 0.59 + blue * 0.11;
        colours.sort_by(|one, other| light(one).total_cmp(&light(other)));

        let step = |n: usize| n as f32 / (STEPS - 1) as f32;
        let mut table = Vec::with_capacity(STEPS * STEPS * STEPS);
        for red in 0..STEPS {
            for green in 0..STEPS {
                for blue in 0..STEPS {
                    let colour = [red, green, blue].map(step);
                    table.push(in_place_of(colour, &colours));
                }
            }
        }
        Some(Self(table))
    }

    /// The colours for each red, green and blue in turn, as `0xFFRRGGBB`.
    #[cfg_attr(not(windows), allow(dead_code))]
    pub fn table(&self) -> &[u32] {
        &self.0
    }

    /// The pixel in the listener's colours. It stays as solid as it is.
    #[cfg_attr(windows, allow(dead_code))]
    pub fn apply(&self, pixel: u32) -> u32 {
        let [blue, green, red, solid] = pixel.to_le_bytes();
        let place = |part: u8| usize::from(part >> 3);
        let other = self.0[(place(red) * STEPS + place(green)) * STEPS + place(blue)];
        let light = u32::from(blue.max(green).max(red));
        let part = light + (light >> 7);
        let red_and_blue = (((other & 0x00FF_00FF) * part) >> 8) & 0x00FF_00FF;
        let green = (((other & 0x0000_FF00) * part) >> 8) & 0x0000_FF00;
        u32::from(solid) << 24 | red_and_blue | green
    }
}

/// Greys go through the palette by how bright they are, and what has a colour goes around it by hue.
fn in_place_of(colour: Light, palette: &[Light]) -> u32 {
    let most = brightest(colour);
    let range = most - colour[0].min(colour[1]).min(colour[2]);
    let count = palette.len();

    let along = most * (count - 1) as f32;
    let first = (along as usize).min(count - 1);
    let grey = between(
        palette[first],
        palette[(first + 1).min(count - 1)],
        along.fract(),
    );

    let around = hue(colour, most, range) * count as f32;
    let first = around as usize % count;
    let vivid = between(palette[first], palette[(first + 1) % count], around.fract());

    let depth = if most > 0.0 { range / most } else { 0.0 };
    let [red, green, blue] = between(grey, vivid, depth).map(|part| (part * 255.0).round() as u32);
    0xFF00_0000 | red << 16 | green << 8 | blue
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pixels_get_the_listeners_colours_and_stay_as_bright() {
        assert!(Tint::new(&[]).is_none());
        let red = Tint::new(&[0xFF_0000]).expect("a tint");
        assert_eq!(red.apply(0xFF00_FF00), 0xFFFF_0000);
        assert_eq!(red.apply(0xFFFF_FFFF), 0xFFFF_0000);
        assert_eq!(red.apply(0xFF00_0000), 0xFF00_0000);
        let half = red.apply(0x8000_0080);
        assert_eq!(half & 0xFF00_FFFF, 0x8000_0000);
        assert!((half >> 16 & 0xFF).abs_diff(0x80) <= 2);
    }

    #[test]
    fn different_colours_stay_different() {
        let tint = Tint::new(&[0xFF_0000, 0x00_FF00, 0x00_00FF]).expect("a tint");
        let [one, two, three] = [0xFFFF_0000, 0xFF00_FF00, 0xFF00_00FF].map(|p| tint.apply(p));
        assert!(one != two && two != three && one != three);
    }
}
