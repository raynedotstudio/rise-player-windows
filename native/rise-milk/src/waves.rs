//! The lines a preset draws from the sound: the one it chooses among `MilkDrop`'s own, and those
//! that its scripts place point by point.

use crate::mesh::Aspect;
use crate::preset::{Number, Numbers, Wave};
use crate::scripts::{within, Common, Moment};
use crate::sketch::{byte, colour, Join, Sketch, Vertex};
use crate::sound::{Listener, DRAWN, FREQUENCIES};
use rise_eel::{Name, Scope, Script, Shared};
use std::f32::consts::{PI, TAU};

/// How many kinds of wave there are.
const MODES: i32 = 8;

/// What a wave is drawn from, apart from the numbers of the preset.
#[derive(Debug, Clone, Copy)]
pub(crate) struct Place<'a> {
    pub(crate) heard: &'a Listener,
    pub(crate) time: f32,
    pub(crate) aspect: Aspect,
    /// Of the picture, in pixels.
    pub(crate) size: [f32; 2],
}

/// Draws the wave that `wave_mode` stands for. `line` is only there to be used again.
pub(crate) fn draw_mode(
    numbers: &Numbers,
    place: &Place<'_>,
    line: &mut Vec<Vertex>,
    sketch: &mut Sketch,
) {
    let mode = (numbers.get(Number::WaveMode) as i32).rem_euclid(MODES);
    let opacity = opacity(mode, numbers, place);
    if opacity < 0.004 {
        return;
    }
    let colour = wave_colour(numbers, opacity);
    line.clear();
    let gap = trace(mode, numbers, place, |x, y| {
        line.push(Vertex::new(x, y, colour));
    });
    let first = sketch.vertices.len();
    let is_additive = numbers.is_on(Number::WaveAdditive);
    let has_dots = numbers.is_on(Number::WaveDots);
    let is_thick = has_dots || numbers.is_on(Number::WaveThick);
    let is_thick = is_thick && place.size[0] >= 512.0;
    let (one, other) = line.split_at(gap.unwrap_or(line.len()));
    if has_dots {
        sketch.add(Join::Points, is_additive, smooth(one).chain(smooth(other)));
        if is_thick {
            sketch.thicken(first, place.size);
        }
        return;
    }
    for line in [one, other] {
        let first = sketch.vertices.len();
        sketch.add(Join::Path, is_additive, smooth(line));
        if is_thick && !line.is_empty() {
            sketch.thicken(first, place.size);
        }
    }
}

fn wave_colour(numbers: &Numbers, opacity: f32) -> [u8; 4] {
    let parts = [Number::WaveR, Number::WaveG, Number::WaveB];
    let mut parts = parts.map(|part| numbers.get(part).clamp(0.0, 1.0));
    let brightest = parts.iter().copied().fold(0.0, f32::max);
    if numbers.is_on(Number::WaveBrighten) && brightest > 0.01 {
        parts = parts.map(|part| part / brightest);
    }
    let [r, g, b] = parts.map(f64::from);
    colour([r, g, b, f64::from(opacity)])
}

fn opacity(mode: i32, numbers: &Numbers, place: &Place<'_>) -> f32 {
    let mut opacity = numbers.get(Number::WaveAlpha);
    // Large pictures have more pixels to light. `MilkDrop` knows the sizes its canvas had then, and
    // this goes on from there for those in between.
    let by_size = |levels: [f32; 4]| match place.size[0] as u32 {
        0..=511 => levels[0],
        512..=1023 => levels[1],
        1024..=2047 => levels[2],
        _ => levels[3],
    };
    match mode {
        1 => opacity *= 1.25,
        2 | 5 => opacity *= by_size([0.07, 0.09, 0.11, 0.13]),
        3 => {
            let treble = place.heard.loudness[2];
            opacity = by_size([0.075, 0.15, 0.22, 0.33]) * 1.3 * treble * treble;
        }
        _ => {}
    }
    if numbers.is_on(Number::WaveAlphaByVolume) {
        let start = numbers.get(Number::WaveAlphaStart);
        let end = numbers.get(Number::WaveAlphaEnd);
        let volume = place.heard.relative.iter().sum::<f32>() * 0.333;
        opacity *= (volume - start) / (end - start);
    }
    within(opacity, 0.0, 1.0)
}

/// Goes through the points of a wave. Gives where a second line starts, if there are two.
fn trace(
    mode: i32,
    numbers: &Numbers,
    place: &Place<'_>,
    mut point: impl FnMut(f32, f32),
) -> Option<usize> {
    let [left, right] = &*place.heard.smooth;
    let (time, aspect) = (place.time, place.aspect);
    let middle_x = numbers.get(Number::WaveX) * 2.0 - 1.0;
    let middle_y = numbers.get(Number::WaveY) * 2.0 - 1.0;
    let mut mystery = numbers.get(Number::WaveMystery);
    if matches!(mode, 0 | 1 | 4) && !(-1.0..=1.0).contains(&mystery) {
        mystery = (mystery * 0.5 + 0.5).rem_euclid(1.0) * 2.0 - 1.0;
    }
    let mut around = |radius: f32, angle: f32| {
        point(
            radius * angle.cos() * aspect.y + middle_x,
            radius * angle.sin() * aspect.x + middle_y,
        );
    };
    match mode {
        // A circle, whose end is bent to meet its start.
        0 => {
            const COUNT: usize = DRAWN / 2;
            const OFFSET: usize = (DRAWN - COUNT) / 2;
            for n in 0..=COUNT {
                let n = n % COUNT;
                let mut radius = 0.5 + 0.4 * right[n + OFFSET] + mystery;
                if n < COUNT / 10 {
                    let part = 0.5 - 0.5 * (n as f32 / (COUNT as f32 * 0.1) * PI).cos();
                    let beyond = 0.5 + 0.4 * right[n + COUNT + OFFSET] + mystery;
                    radius = beyond * (1.0 - part) + radius * part;
                }
                let turn = n as f32 / (COUNT - 1) as f32 * TAU;
                around(radius, turn + time * 0.2);
            }
        }
        // A spiral that turns with time.
        1 => {
            for n in 0..DRAWN / 2 {
                let radius = 0.53 + 0.43 * right[n] + mystery;
                around(radius, left[n + 32] * 1.57 + time * 2.3);
            }
        }
        // One channel against the other.
        2 | 3 => {
            for n in 0..DRAWN {
                point(
                    right[n] * aspect.y + middle_x,
                    left[n + 32] * aspect.x + middle_y,
                );
            }
        }
        // Handwriting from left to right, which has some momentum.
        4 => {
            let count = DRAWN.min(place.size[0] as usize / 3);
            let offset = (DRAWN - count) / 2;
            let keep = 0.45 + 0.5 * (mystery * 0.5 + 0.5);
            let mut last = [[0.0_f32; 2]; 2];
            for n in 0..count {
                let mut x = -1.0 + 2.0 * (n as f32 / count as f32) + middle_x;
                x += right[n + 25 + offset] * 0.44;
                let mut y = left[n + offset] * 0.47 + middle_y;
                if n > 1 {
                    x = x * (1.0 - keep) + keep * (last[1][0] * 2.0 - last[0][0]);
                    y = y * (1.0 - keep) + keep * (last[1][1] * 2.0 - last[0][1]);
                }
                last = [last[1], [x, y]];
                point(x, y);
            }
        }
        // An explosion.
        5 => {
            let (sin, cos) = (time * 0.3).sin_cos();
            for n in 0..DRAWN {
                let x = right[n] * left[n + 32] + left[n] * right[n + 32];
                let y = right[n] * right[n] - left[n + 32] * left[n + 32];
                point(
                    (x * cos - y * sin) * aspect.y + middle_x,
                    (x * sin + y * cos) * aspect.x + middle_y,
                );
            }
        }
        // The waveform along a line at any angle, or both channels next to each other.
        _ => {
            let count = (DRAWN / 2).min(place.size[0] as usize / 3);
            let offset = (DRAWN - count) / 2;
            let angle = 1.57 * mystery;
            let [start, end] = across(angle, middle_x);
            let step = [
                (end[0] - start[0]) / count as f32,
                (end[1] - start[1]) / count as f32,
            ];
            let up = step[1].atan2(step[0]) + 1.57;
            let mut line = |samples: &[f32], apart: f32| {
                for n in 0..count {
                    let height = 0.25 * samples[n + offset] + apart;
                    point(
                        start[0] + step[0] * n as f32 + up.cos() * height,
                        start[1] + step[1] * n as f32 + up.sin() * height,
                    );
                }
            };
            if mode == 6 {
                line(left, 0.0);
            } else {
                let apart = (middle_y * 0.5 + 0.5).powi(2);
                line(left, apart);
                line(right, -apart);
                return Some(count);
            }
        }
    }
    None
}

/// The ends of a line across the whole picture, `aside` from its middle.
fn across(angle: f32, aside: f32) -> [[f32; 2]; 2] {
    const EDGE: f32 = 1.1;
    let (sin, cos) = angle.sin_cos();
    let (up, right) = (angle + 1.57).sin_cos();
    let mut ends = [-3.0, 3.0].map(|far| [aside * right + cos * far, aside * up + sin * far]);
    for end in 0..2 {
        for (axis, edge) in [(0, EDGE), (0, -EDGE), (1, EDGE), (1, -EDGE)] {
            let (this, other) = (ends[end], ends[1 - end]);
            if this[axis] * edge.signum() > EDGE {
                let part = (edge - other[axis]) / (this[axis] - other[axis]);
                ends[end] = [0, 1].map(|n| other[n] + (this[n] - other[n]) * part);
            }
        }
    }
    ends
}

/// Puts a point between every two, on a curve through those around it.
fn smooth(line: &[Vertex]) -> impl Iterator<Item = Vertex> + '_ {
    let last = line.len().saturating_sub(1);
    (0..(line.len() * 2).saturating_sub(1)).map(move |n| {
        let at = n / 2;
        let vertex = line[at];
        if n % 2 == 0 {
            return vertex;
        }
        let around = [at.saturating_sub(1), at, at + 1, (at + 2).min(last)];
        let mix = |axis: usize| {
            let [a, b, c, d] = around.map(|at| line[at].at[axis]);
            (1.15 * (b + c) - 0.15 * (a + d)) / 2.0
        };
        Vertex::new(mix(0), mix(1), vertex.colour)
    })
}

const COLOUR: [&str; 4] = ["r", "g", "b", "a"];

/// A line with scripts of its own, ready to run.
#[derive(Debug)]
pub(crate) struct ScriptedWave {
    wave: Wave,
    frame: Scope,
    frame_common: Common,
    frame_colour: [Name; 4],
    samples: Name,
    per_frame: Script,
    temporary: [f64; Common::TEMPORARIES],
    point: Scope,
    point_common: Common,
    point_colour: [Name; 4],
    /// `sample`, `value1`, `value2`, `x` and `y`.
    place: [Name; 5],
    per_point: Script,
}

impl ScriptedWave {
    pub(crate) fn new(
        wave: Wave,
        moment: &Moment,
        q: &[f64; Common::GIVEN],
        shared: &mut Shared,
    ) -> Self {
        let (mut frame, mut point) = (Scope::default(), Scope::default());
        let init = frame.read(&wave.init);
        let mut scripted = Self {
            frame_common: Common::new(&mut frame),
            frame_colour: frame.names(COLOUR),
            samples: frame.name("samples"),
            per_frame: frame.read(&wave.per_frame),
            temporary: [0.0; Common::TEMPORARIES],
            point_common: Common::new(&mut point),
            point_colour: point.names(COLOUR),
            place: point.names(["sample", "value1", "value2", "x", "y"]),
            per_point: point.read(&wave.per_point),
            wave,
            frame,
            point,
        };
        if !init.is_empty() {
            scripted.prepare(moment, q);
            scripted.frame.run(&init, shared);
            scripted.temporary = scripted.frame_common.temporaries(&scripted.frame);
        }
        scripted
    }

    pub(crate) fn needs_spectrum(&self) -> bool {
        self.wave.is_spectrum
    }

    fn prepare(&mut self, moment: &Moment, q: &[f64; Common::GIVEN]) {
        let scope = &mut self.frame;
        self.frame_common.set(scope, moment, q, &self.temporary);
        for (name, part) in self.frame_colour.iter().zip(self.wave.colour) {
            scope.set(*name, f64::from(part));
        }
        scope.set(self.samples, f64::from(self.wave.samples));
    }

    pub(crate) fn draw(
        &mut self,
        moment: &Moment,
        q: &[f64; Common::GIVEN],
        shared: &mut Shared,
        place: &Place<'_>,
        line: &mut Vec<Vertex>,
        sketch: &mut Sketch,
    ) {
        self.prepare(moment, q);
        self.frame.run(&self.per_frame, shared);
        let count = (self.frame.get(self.samples) as i32).clamp(0, FREQUENCIES as i32) as usize;
        if count < if self.wave.has_dots { 1 } else { 2 } {
            return;
        }
        let common = &self.frame_common;
        let (q, temporary) = (common.given(&self.frame), common.temporaries(&self.frame));
        self.point_common
            .set(&mut self.point, moment, &q, &temporary);
        let mut values = [[0.0; FREQUENCIES]; 2];
        self.samples(place.heard, count, &mut values);
        let base = self.frame_colour.map(|part| self.frame.get(part));
        line.clear();
        for n in 0..count {
            line.push(self.point(n, count, &values, base, shared, place.aspect));
        }
        self.join(line, place.size, sketch);
    }

    fn point(
        &mut self,
        n: usize,
        count: usize,
        values: &[[f32; FREQUENCIES]; 2],
        colour: [f64; 4],
        shared: &mut Shared,
        aspect: Aspect,
    ) -> Vertex {
        let scope = &mut self.point;
        let [left, right] = [0, 1].map(|channel| f64::from(values[channel][n]));
        let sample = n as f64 / count.saturating_sub(1).max(1) as f64;
        let place = [sample, left, right, 0.5 + left, 0.5 + right];
        for (name, value) in self.place.iter().zip(place) {
            scope.set(*name, value);
        }
        for (name, part) in self.point_colour.iter().zip(colour) {
            scope.set(*name, part);
        }
        scope.run(&self.per_point, shared);
        let [_, _, _, x, y] = self.place;
        Vertex::new(
            (scope.get(x) * 2.0 - 1.0) as f32 / aspect.x,
            (scope.get(y) * 2.0 - 1.0) as f32 / aspect.y,
            self.point_colour.map(|part| byte(scope.get(part))),
        )
    }

    /// The part of the sound that the points stand for, smoothed there and back.
    fn samples(&self, heard: &Listener, count: usize, values: &mut [[f32; FREQUENCIES]; 2]) {
        let wave = &self.wave;
        let keep = (wave.smoothing * 0.98).max(0.0).sqrt();
        let new = 1.0 - keep;
        let scale = wave.scaling * if wave.is_spectrum { 0.15 } else { 0.004 };
        let (step, first) = if wave.is_spectrum {
            let step = (FREQUENCIES as i32 - wave.separation) as f32 / count as f32;
            (step, [0, 0])
        } else {
            let middle = (DRAWN as i32 - count as i32) / 2;
            (
                1.0,
                [middle - wave.separation / 2, middle + wave.separation / 2],
            )
        };
        for (channel, values) in values.iter_mut().enumerate() {
            let samples: &[f32] = if wave.is_spectrum {
                &heard.spectrum[channel]
            } else {
                &heard.waveform[channel]
            };
            let sample = |n: usize| {
                let at = (n as f32 * step) as i32 + first[channel];
                samples[at.clamp(0, samples.len() as i32 - 1) as usize]
            };
            let values = &mut values[..count];
            let mut last = sample(0);
            values[0] = last;
            for (n, value) in values.iter_mut().enumerate().skip(1) {
                last = sample(n) * new + last * keep;
                *value = last;
            }
            for value in values.iter_mut().rev().skip(1) {
                last = *value * new + last * keep;
                *value = last;
            }
            for value in values {
                *value *= scale;
            }
        }
    }

    fn join(&self, line: &[Vertex], size: [f32; 2], sketch: &mut Sketch) {
        let is_additive = self.wave.is_additive;
        if !self.wave.has_dots {
            let first = sketch.vertices.len();
            sketch.add(Join::Path, is_additive, smooth(line));
            if self.wave.is_thick {
                sketch.thicken(first, size);
            }
            return;
        }
        let pixels = if size[0] >= 1024.0 { 2.0 } else { 1.0 };
        let pixels = pixels + if self.wave.is_thick { 1.0 } else { 0.0 };
        if pixels == 1.0 {
            sketch.add(Join::Points, is_additive, line.iter().copied());
            return;
        }
        let (x, y) = (pixels / size[0], pixels / size[1]);
        let squares = line.iter().flat_map(|dot| {
            let corners = [(-x, y), (x, y), (x, -y), (-x, y), (x, -y), (-x, -y)];
            corners.map(|(x, y)| Vertex::new(dot.at[0] + x, dot.at[1] + y, dot.colour))
        });
        sketch.add(Join::Triangles, is_additive, squares);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::preset::Preset;
    use rise_eel::Sound;

    fn heard() -> Listener {
        let mut sound = Sound::default();
        for channel in &mut sound.waveform {
            for (n, sample) in channel.iter_mut().enumerate() {
                *sample = (n as f32 * 0.1).sin() * 0.5;
            }
        }
        let mut listener = Listener::new();
        listener.hear(&sound, 0, 60.0, true);
        listener.smoothen(1.0, 0.5);
        listener
    }

    fn place(heard: &Listener) -> Place<'_> {
        Place {
            heard,
            time: 1.0,
            aspect: Aspect::of(960.0, 540.0),
            size: [960.0, 540.0],
        }
    }

    fn draw(text: &str) -> Sketch {
        let heard = heard();
        let mut sketch = Sketch::default();
        let numbers = Preset::read(text).numbers;
        draw_mode(&numbers, &place(&heard), &mut Vec::new(), &mut sketch);
        sketch
    }

    #[test]
    fn every_mode_draws_a_line() {
        for (mode, lines, points) in [
            (0, 1, 241),
            (1, 1, 240),
            (2, 1, 480),
            (3, 1, 480),
            (4, 1, 320),
            (5, 1, 480),
            (6, 1, 240),
            (7, 2, 240),
            (8, 1, 241),
        ] {
            let sketch = draw(&format!("nWaveMode={mode}\nwave_x=0.5\nwave_y=0.5"));
            assert_eq!(sketch.draws.len(), lines, "{mode}");
            assert_eq!(sketch.draws[0].count, points * 2 - 1, "{mode}");
            let is_finite = |v: &Vertex| v.at.iter().all(|at| at.is_finite());
            assert!(sketch.vertices.iter().all(is_finite));
        }
    }

    #[test]
    fn a_circle_closes() {
        let sketch = draw("nWaveMode=0\nwave_x=0.5\nwave_y=0.5");
        assert_eq!(sketch.vertices[0].at, sketch.vertices[480].at);
    }

    #[test]
    fn a_wave_nobody_can_see_is_not_drawn() {
        assert!(draw("fWaveAlpha=0.001").draws.is_empty());
        assert!(draw("fWaveAlpha=-1").draws.is_empty());
    }

    #[test]
    fn a_line_goes_from_edge_to_edge() {
        let [start, end] = across(0.0, 0.0);
        assert!((start[0] + 1.1).abs() < 1e-5 && (end[0] - 1.1).abs() < 1e-5);
        let [start, end] = across(0.8, 0.3);
        assert!(start.iter().chain(&end).all(|at| at.abs() < 1.1001));
    }

    #[test]
    fn scripts_place_points() {
        let text = "wavecode_0_enabled=1\nwavecode_0_samples=100\nwave_0_init1=t1=0.25;\n\
                    wave_0_per_frame1=samples=3; t2=t1*2;\n\
                    wave_0_per_point1=x=sample; y=t2+q1; r=sample; a=0.5;";
        let wave = Preset::read(text).waves.remove(0);
        let (moment, mut q) = (Moment::default(), [0.0; Common::GIVEN]);
        let mut shared = Shared::default();
        let mut wave = ScriptedWave::new(wave, &moment, &q, &mut shared);
        q[0] = 0.25;
        let (heard, mut sketch) = (heard(), Sketch::default());
        let (place, mut line) = (place(&heard), Vec::new());
        wave.draw(&moment, &q, &mut shared, &place, &mut line, &mut sketch);
        assert_eq!(sketch.vertices.len(), 5);
        let last = sketch.vertices[4];
        assert_eq!(last.at[0], 1.0);
        assert!((last.at[1] - 0.5 * 960.0 / 540.0).abs() < 1e-5);
        assert_eq!(last.colour, [255, 255, 255, 127]);
        assert_eq!(sketch.vertices[0].colour, [0, 255, 255, 127]);
    }
}
