//! What is drawn over the warped picture, or under it: vertices, and how to join them.

/// Positions go from -1 to 1, right and up. Textures go from 0 to 1, right and down.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
#[repr(C)]
pub(crate) struct Vertex {
    pub(crate) at: [f32; 2],
    pub(crate) texture: [f32; 2],
    /// Red, green, blue and opacity.
    pub(crate) colour: [u8; 4],
}

impl Vertex {
    pub(crate) fn new(x: f32, y: f32, colour: [u8; 4]) -> Self {
        Self {
            at: [x, y],
            texture: [0.5, 0.5],
            colour,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Join {
    Points,
    /// Two vertices each.
    Lines,
    /// One line through all of them.
    Path,
    /// Three vertices each.
    Triangles,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Draw {
    pub(crate) join: Join,
    /// Adds light, rather than covering what is there.
    pub(crate) is_additive: bool,
    /// Shows the last picture.
    pub(crate) is_textured: bool,
    pub(crate) first: u32,
    pub(crate) count: u32,
}

#[derive(Debug, Default)]
pub(crate) struct Sketch {
    pub(crate) vertices: Vec<Vertex>,
    pub(crate) draws: Vec<Draw>,
}

impl Sketch {
    pub(crate) fn clear(&mut self) {
        self.vertices.clear();
        self.draws.clear();
    }

    pub(crate) fn add(
        &mut self,
        join: Join,
        is_additive: bool,
        vertices: impl IntoIterator<Item = Vertex>,
    ) {
        self.draw(join, is_additive, false, vertices);
    }

    pub(crate) fn add_textured(
        &mut self,
        is_additive: bool,
        vertices: impl IntoIterator<Item = Vertex>,
    ) {
        self.draw(Join::Triangles, is_additive, true, vertices);
    }

    fn draw(
        &mut self,
        join: Join,
        is_additive: bool,
        is_textured: bool,
        vertices: impl IntoIterator<Item = Vertex>,
    ) {
        let first = self.vertices.len() as u32;
        self.vertices.extend(vertices);
        let new = Draw {
            join,
            is_additive,
            is_textured,
            first,
            count: self.vertices.len() as u32 - first,
        };
        if new.count == 0 {
            return;
        }
        match self.draws.last_mut() {
            // What is drawn the same way is drawn at once, unless that would join two paths.
            Some(last)
                if join != Join::Path
                    && *last
                        == (Draw {
                            first: last.first,
                            count: last.count,
                            ..new
                        }) =>
            {
                last.count += new.count;
            }
            _ => self.draws.push(new),
        }
    }

    /// Two triangles with these corners, in the order they are around it.
    pub(crate) fn add_quad(&mut self, corners: [Vertex; 4]) {
        let [a, b, c, d] = corners;
        self.add(Join::Triangles, false, [a, b, c, a, c, d]);
    }

    /// Draws again what was added since `from`, one pixel to the right, then down, then back to the
    /// left, so that lines and dots are twice as thick.
    pub(crate) fn thicken(&mut self, from: usize, size: [f32; 2]) {
        let (Some(&draw), end) = (self.draws.last(), self.vertices.len()) else {
            return;
        };
        let (right, down) = (2.0 / size[0], 2.0 / size[1]);
        for (x, y) in [(right, 0.0), (right, -down), (0.0, -down)] {
            let start = self.vertices.len();
            self.vertices.extend_from_within(from..end);
            for vertex in &mut self.vertices[start..] {
                vertex.at[0] += x;
                vertex.at[1] += y;
            }
            let first = start as u32;
            let count = (end - from) as u32;
            self.draws.push(Draw {
                first,
                count,
                ..draw
            });
        }
    }
}

/// A part of a colour as `MilkDrop` stores it: what is below 0 or above 1 starts again at the other
/// end. Many presets count on that.
pub(crate) fn byte(part: f64) -> u8 {
    let value = part * 255.0;
    if value.abs() < f64::from(i32::MAX) {
        value as i32 as u8
    } else {
        0
    }
}

pub(crate) fn colour(parts: [f64; 4]) -> [u8; 4] {
    parts.map(byte)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn colours_wrap_around() {
        assert_eq!(colour([0.0, 0.5, 1.0, 1.1]), [0, 127, 255, 24]);
        assert_eq!(byte(-0.1), 231);
        assert_eq!(byte(f64::NAN), 0);
        assert_eq!(byte(1e30), 0);
    }

    #[test]
    fn what_is_alike_is_drawn_at_once() {
        let mut sketch = Sketch::default();
        let vertex = Vertex::default();
        sketch.add(Join::Triangles, false, [vertex; 3]);
        sketch.add(Join::Triangles, false, [vertex; 3]);
        sketch.add(Join::Triangles, true, [vertex; 3]);
        sketch.add(Join::Path, true, [vertex; 3]);
        sketch.add(Join::Path, true, [vertex; 3]);
        sketch.add(Join::Path, true, []);
        let counts: Vec<u32> = sketch.draws.iter().map(|draw| draw.count).collect();
        assert_eq!(counts, [6, 3, 3, 3]);
    }

    #[test]
    fn thick_lines_are_drawn_four_times() {
        let mut sketch = Sketch::default();
        sketch.add(Join::Path, false, [Vertex::default(); 2]);
        sketch.thicken(0, [200.0, 100.0]);
        assert_eq!(sketch.draws.len(), 4);
        assert_eq!(sketch.vertices[2].at, [0.01, 0.0]);
        assert_eq!(sketch.vertices[4].at, [0.01, -0.02]);
        assert_eq!(sketch.draws[3].first, 6);
    }
}
