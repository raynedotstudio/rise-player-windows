//! The figures a preset draws: those of its scripts, the borders, the dark spot in the middle, and
//! the lines that show how the picture moves.

use crate::mesh::{source_at, Aspect};
use crate::preset::{Number, Numbers, Shape, SHAPE_NUMBERS};
use crate::scripts::{Common, Moment};
use crate::sketch::{byte, colour, Join, Sketch, Vertex};
use rise_eel::{Name, Scope, Script, Shared};
use std::f32::consts::{FRAC_PI_4, TAU};

const NUMBERS: usize = SHAPE_NUMBERS.len();

/// A shape with its scripts, ready to run.
#[derive(Debug)]
pub(crate) struct ScriptedShape {
    shape: Shape,
    scope: Scope,
    common: Common,
    names: [Name; NUMBERS],
    instance: Name,
    per_frame: Script,
    temporary: [f64; Common::TEMPORARIES],
}

impl ScriptedShape {
    pub(crate) fn new(
        shape: Shape,
        moment: &Moment,
        q: &[f64; Common::GIVEN],
        shared: &mut Shared,
    ) -> Self {
        let mut scope = Scope::default();
        let init = scope.read(&shape.init);
        let mut scripted = Self {
            common: Common::new(&mut scope),
            names: scope.names(SHAPE_NUMBERS.map(|(_, name, _)| name)),
            instance: scope.name("instance"),
            per_frame: scope.read(&shape.per_frame),
            temporary: [0.0; Common::TEMPORARIES],
            shape,
            scope,
        };
        if !init.is_empty() {
            scripted.prepare(0, moment, q);
            scripted.scope.run(&init, shared);
            scripted.temporary = scripted.common.temporaries(&scripted.scope);
        }
        scripted
    }

    fn prepare(&mut self, instance: usize, moment: &Moment, q: &[f64; Common::GIVEN]) {
        self.common.set(&mut self.scope, moment, q, &self.temporary);
        for (name, number) in self.names.iter().zip(self.shape.numbers) {
            self.scope.set(*name, f64::from(number));
        }
        self.scope.set(self.instance, instance as f64);
    }

    pub(crate) fn draw(
        &mut self,
        moment: &Moment,
        q: &[f64; Common::GIVEN],
        shared: &mut Shared,
        aspect: Aspect,
        size: [f32; 2],
        sketch: &mut Sketch,
    ) {
        for instance in 0..self.shape.instances {
            self.prepare(instance, moment, q);
            self.scope.run(&self.per_frame, shared);
            let numbers = self.names.map(|name| self.scope.get(name));
            draw_shape(&numbers, aspect, size, sketch);
        }
    }
}

/// `numbers` are in the order of [`SHAPE_NUMBERS`].
fn draw_shape(numbers: &[f64; NUMBERS], aspect: Aspect, size: [f32; 2], sketch: &mut Sketch) {
    let [x, y, radius, angle, picture_angle, picture_zoom, sides, rest @ ..] = *numbers;
    let [is_textured, is_additive, is_thick, _, rest @ ..] = rest;
    let [r, g, b, a, r2, g2, b2, a2, border_r, border_g, border_b, border_a] = rest;
    let sides = (sides as i32).clamp(3, 100);
    let edge = colour([r2, g2, b2, a2]);
    let middle = Vertex::new(
        (x * 2.0 - 1.0) as f32,
        (y * 2.0 - 1.0) as f32,
        colour([r, g, b, a]),
    );
    let (radius, angle) = (radius as f32, angle as f32);
    let (picture_zoom, picture_angle) = (picture_zoom as f32, picture_angle as f32);
    let corner = |n: i32| {
        let turn = (n % sides) as f32 / sides as f32 * TAU + FRAC_PI_4;
        let (sin, cos) = (turn + angle).sin_cos();
        let (down, right) = (turn + picture_angle).sin_cos();
        Vertex {
            at: [
                middle.at[0] + radius * cos * aspect.y,
                middle.at[1] - radius * sin,
            ],
            texture: [
                0.5 + 0.5 * right / picture_zoom * aspect.y,
                0.5 + 0.5 * down / picture_zoom,
            ],
            colour: edge,
        }
    };
    let is_on = |number: f64| number as i32 != 0;
    let is_seen = middle.colour[3] != 0 || edge[3] != 0;
    if is_seen {
        let triangles = (0..sides).flat_map(|n| [middle, corner(n), corner(n + 1)]);
        if is_on(is_textured) {
            sketch.add_textured(is_on(is_additive), triangles);
        } else {
            sketch.add(Join::Triangles, is_on(is_additive), triangles);
        }
    }
    let border = colour([border_r, border_g, border_b, border_a]);
    if border_a <= 0.0 || border[3] == 0 {
        return;
    }
    let (right, down) = (2.0 / size[0], 2.0 / size[1]);
    let places = [(0.0, 0.0), (right, 0.0), (right, -down), (0.0, -down)];
    let count = if is_on(is_thick) { 4 } else { 1 };
    for (x, y) in &places[..count] {
        let corner = |n| {
            let [across, up] = corner(n).at;
            Vertex::new(across + x, up + y, border)
        };
        let sides = (0..sides).flat_map(|n| [corner(n), corner(n + 1)]);
        sketch.add(Join::Lines, is_on(is_additive), sides);
    }
}

/// A little darkness in the middle, against light that builds up where nothing moves.
pub(crate) fn darken_centre(numbers: &Numbers, aspect: Aspect, sketch: &mut Sketch) {
    const SIZE: f32 = 0.05;
    if !numbers.is_on(Number::DarkenCentre) {
        return;
    }
    let middle = Vertex::new(0.0, 0.0, [0, 0, 0, byte(3.0 / 32.0)]);
    let corners = [(-1.0, 0.0), (0.0, -1.0), (1.0, 0.0), (0.0, 1.0)]
        .map(|(x, y)| Vertex::new(x * SIZE * aspect.y, y * SIZE, [0; 4]));
    let triangles = (0..4).flat_map(|n| [middle, corners[n], corners[(n + 1) % 4]]);
    sketch.add(Join::Triangles, false, triangles);
}

/// A frame around the picture, and another inside of that.
pub(crate) fn draw_borders(numbers: &Numbers, sketch: &mut Sketch) {
    use Number::{
        InnerA, InnerB, InnerG, InnerR, InnerSize, OuterA, OuterB, OuterG, OuterR, OuterSize,
    };
    let size = |number| numbers.get(number);
    let outer = 1.0 - size(OuterSize);
    for (parts, inside, outside) in [
        ([OuterR, OuterG, OuterB, OuterA], outer, 1.0),
        (
            [InnerR, InnerG, InnerB, InnerA],
            outer - size(InnerSize),
            outer,
        ),
    ] {
        if numbers.get(parts[3]) <= 0.001 {
            continue;
        }
        let colour = colour(parts.map(|part| f64::from(numbers.get(part))));
        let mut corners = [
            [inside, inside],
            [outside, outside],
            [outside, -outside],
            [inside, -inside],
        ];
        for _ in 0..4 {
            sketch.add_quad(corners.map(|[x, y]| Vertex::new(x, y, colour)));
            corners = corners.map(|[x, y]| [-y, x]);
        }
    }
}

/// Lines from places in the picture to where they came from. `sources` is the last warp grid.
pub(crate) fn draw_vectors(
    numbers: &Numbers,
    sources: &[[f32; 2]],
    width: f32,
    sketch: &mut Sketch,
) {
    use Number::{VectorsA, VectorsB, VectorsG, VectorsR};
    if numbers.get(VectorsA) < 0.001 {
        return;
    }
    let count = |number, most: i32| {
        let number = numbers.get(number);
        let whole = number as i32;
        if whole > most {
            (most, most as f32)
        } else {
            (whole, number)
        }
    };
    let (columns, across) = count(Number::VectorsX, 64);
    let (rows, down) = count(Number::VectorsY, 48);
    let colour = [VectorsR, VectorsG, VectorsB, VectorsA];
    let colour = byte_colour(colour.map(|part| numbers.get(part)));
    let length = numbers.get(Number::VectorsLength);
    let (dx, dy) = (
        numbers.get(Number::VectorsDx),
        numbers.get(Number::VectorsDy),
    );
    let inside = 0.0001..0.9999;
    for row in 0..rows {
        let y = (row as f32 + 0.25) / (down + 0.25 - 1.0) - dy;
        if !inside.contains(&y) {
            continue;
        }
        let lines = (0..columns).filter_map(|column| {
            let x = (column as f32 + 0.25) / (across + 0.25 - 1.0) + dx;
            if !inside.contains(&x) {
                return None;
            }
            let source = source_at(sources, x, y)?;
            let way = [source[0] - x, 1.0 - source[1] - y];
            let [right, up] = at_least(way.map(|way| way * length), 1.0 / width);
            // `MilkDrop` draws them upside down.
            let vertex = |x: f32, y: f32| Vertex::new(x * 2.0 - 1.0, 1.0 - y * 2.0, colour);
            Some([vertex(x, y), vertex(x + right, y + up)])
        });
        sketch.add(Join::Lines, false, lines.flatten());
    }
}

fn byte_colour(parts: [f32; 4]) -> [u8; 4] {
    colour(parts.map(f64::from))
}

/// Makes a way as long as `least`, if it is shorter.
fn at_least(way: [f32; 2], least: f32) -> [f32; 2] {
    let length = way[0].hypot(way[1]);
    if length > least {
        way
    } else if length > 1e-8 {
        way.map(|way| way * least / length)
    } else {
        [least; 2]
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::preset::Preset;

    const SIZE: [f32; 2] = [960.0, 540.0];

    fn aspect() -> Aspect {
        Aspect::of(SIZE[0], SIZE[1])
    }

    fn shape(text: &str) -> Sketch {
        let shape = Preset::read(&format!("shapecode_0_enabled=1\n{text}"));
        let shape = shape.shapes.into_iter().next().expect("a shape");
        let (moment, q) = (Moment::default(), [0.0; Common::GIVEN]);
        let mut shared = Shared::default();
        let mut shape = ScriptedShape::new(shape, &moment, &q, &mut shared);
        let mut sketch = Sketch::default();
        shape.draw(&moment, &q, &mut shared, aspect(), SIZE, &mut sketch);
        sketch
    }

    #[test]
    fn a_square_has_four_triangles_and_a_border() {
        let sketch = shape("shapecode_0_rad=0.5\nshapecode_0_y=0.75");
        assert_eq!(sketch.draws.len(), 2);
        assert_eq!(sketch.draws[0].count, 12);
        assert_eq!(sketch.draws[1].count, 8);
        assert_eq!(sketch.vertices[0].at, [0.0, 0.5]);
        assert_eq!(sketch.vertices[0].colour, [255, 0, 0, 255]);
        let corner = sketch.vertices[1];
        assert!((corner.at[1] - (0.5 - 0.5 * FRAC_PI_4.sin())).abs() < 1e-6);
        assert_eq!(sketch.vertices[2], sketch.vertices[4]);
    }

    #[test]
    fn instances_run_their_script() {
        let sketch = shape(
            "shapecode_0_num_inst=3\nshape_0_init1=t1=0.1;\nshapecode_0_border_a=0\n\
             shape_0_per_frame1=x=instance*t1; t1=5; sides=3; textured=1;",
        );
        assert_eq!(sketch.draws.len(), 1);
        assert!(sketch.draws[0].is_textured);
        assert_eq!(sketch.draws[0].count, 27);
        assert!((sketch.vertices[18].at[0] + 0.6).abs() < 1e-6);
    }

    #[test]
    fn borders_are_there_when_they_can_be_seen() {
        let draw = |text: &str| {
            let mut sketch = Sketch::default();
            draw_borders(&Preset::read(text).numbers, &mut sketch);
            sketch.vertices.len()
        };
        assert_eq!(draw(""), 0);
        assert_eq!(draw("ob_a=1"), 24);
        assert_eq!(draw("ob_a=1\nib_a=0.5"), 48);
    }

    #[test]
    fn vectors_are_at_least_a_pixel_long() {
        let points = crate::mesh::warp_points(aspect());
        let still = |point: &crate::mesh::Point| [point.at[0] * 0.5 + 0.5, 0.5 - point.at[1] * 0.5];
        let sources: Vec<[f32; 2]> = points.iter().map(still).collect();
        let mut sketch = Sketch::default();
        let numbers = Preset::read("mv_a=1\nnMotionVectorsX=4\nnMotionVectorsY=3").numbers;
        draw_vectors(&numbers, &sources, SIZE[0], &mut sketch);
        assert_eq!(sketch.draws.len(), 1);
        assert_eq!(sketch.vertices.len() % 2, 0);
        for line in sketch.vertices.chunks(2) {
            let [from, to] = [line[0].at, line[1].at];
            let length = (from[0] - to[0]).hypot(from[1] - to[1]);
            assert!(length >= 1.9 / SIZE[0], "{length}");
        }
    }
}
