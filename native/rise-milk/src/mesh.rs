//! The two grids a picture is drawn on. The warp grid says for each of its points which place of
//! the last picture is to be seen there.

use std::f32::consts::PI;

pub(crate) const COLUMNS: usize = 48;
pub(crate) const ROWS: usize = 36;
/// How many points the warp grid has.
pub(crate) const POINTS: usize = (COLUMNS + 1) * (ROWS + 1);

/// How a picture's width and height compare: the longer side is 1.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Aspect {
    pub(crate) x: f32,
    pub(crate) y: f32,
}

impl Aspect {
    pub(crate) fn of(width: f32, height: f32) -> Self {
        Self {
            x: if height > width { width / height } else { 1.0 },
            y: if width > height { height / width } else { 1.0 },
        }
    }
}

/// A point of a grid: where it is, from -1 to 1 to the right and up, how far it is from the middle,
/// and in which direction.
#[derive(Debug, Clone, Copy, PartialEq)]
#[repr(C)]
pub(crate) struct Point {
    pub(crate) at: [f32; 2],
    pub(crate) radius: f32,
    pub(crate) angle: f32,
}

/// The points of the warp grid, row by row from the bottom.
pub(crate) fn warp_points(aspect: Aspect) -> Vec<Point> {
    let mut points = Vec::with_capacity(POINTS);
    for row in 0..=ROWS {
        for column in 0..=COLUMNS {
            let x = column as f32 / COLUMNS as f32 * 2.0 - 1.0;
            let y = row as f32 / ROWS as f32 * 2.0 - 1.0;
            let is_middle = row == ROWS / 2 && column == COLUMNS / 2;
            let (across, up) = (x * aspect.x, y * aspect.y);
            points.push(Point {
                at: [x, y],
                radius: across.hypot(up),
                angle: if is_middle { 0.0 } else { up.atan2(across) },
            });
        }
    }
    points
}

/// The angle jumps from -pi to pi along the left half of the middle row. For it not to run through
/// everything in between, the row is there twice: once for what is below, once for what is above.
pub(crate) fn split<T: Copy>(points: &[T], split: &mut Vec<T>) {
    let above = (ROWS / 2) * (COLUMNS + 1);
    split.clear();
    split.extend_from_slice(&points[..above + COLUMNS + 1]);
    split.extend_from_slice(&points[above..]);
}

/// [`warp_points`], split.
pub(crate) fn split_points(points: &[Point]) -> Vec<Point> {
    let mut both = Vec::with_capacity(points.len() + COLUMNS + 1);
    split(points, &mut both);
    let below = (ROWS / 2) * (COLUMNS + 1);
    for column in 0..COLUMNS / 2 {
        both[below + column].angle = -PI;
        both[below + COLUMNS + 1 + column].angle = PI;
    }
    both
}

/// The triangles of the split warp grid.
pub(crate) fn warp_triangles() -> Vec<u16> {
    let mut triangles = Vec::with_capacity(COLUMNS * ROWS * 6);
    let width = COLUMNS + 1;
    for row in (0..=ROWS).filter(|row| *row != ROWS / 2) {
        for column in 0..COLUMNS {
            let at = row * width + column;
            let corners = [at, at + 1, at + width, at + 1, at + width, at + width + 1];
            triangles.extend(corners.map(|corner| corner as u16));
        }
    }
    triangles
}

/// The points of the grid the finished picture is drawn on. They are closer to each other near the
/// middle, where the angle changes most, and the two lines through the middle are there twice.
pub(crate) fn composite_points(aspect: Aspect) -> Vec<Point> {
    let middle = |n: usize, count: usize| match n {
        _ if n == count / 2 - 1 => Some(0_usize),
        _ if n == count / 2 => Some(1),
        _ => None,
    };
    let place =
        |n: usize, count: usize| to_middle((n - n / (count / 2)) as f32 / (count - 2) as f32);
    let longest = aspect.x.hypot(aspect.y);
    let mut points = Vec::with_capacity(ACROSS * DOWN);
    for row in 0..DOWN {
        for column in 0..ACROSS {
            let x = place(column, ACROSS) * 2.0 - 1.0;
            // The angle grows towards the bottom here, as `MilkDrop`'s does.
            let y = place(row, DOWN) * 2.0 - 1.0;
            let quarters = match (middle(column, ACROSS), middle(row, DOWN)) {
                (Some(0), Some(0)) => Some(2.5),
                (Some(0), Some(_)) => Some(1.5),
                (Some(_), Some(0)) => Some(3.5),
                (Some(_), Some(_)) => Some(0.5),
                (Some(_), None) => Some(if row < DOWN / 2 { 3.0 } else { 1.0 }),
                (None, Some(half)) => Some(match (column < ACROSS / 2, half) {
                    (true, _) => 2.0,
                    (false, 0) => 4.0,
                    (false, _) => 0.0,
                }),
                (None, None) => None,
            };
            let (across, down) = (x * aspect.x, y * aspect.y);
            let angle = match quarters {
                Some(quarters) => quarters * PI / 2.0,
                None => down.atan2(across).rem_euclid(2.0 * PI),
            };
            points.push(Point {
                at: [x, -y],
                radius: across.hypot(down) / longest,
                angle,
            });
        }
    }
    points
}

const ACROSS: usize = 32;
const DOWN: usize = 24;

/// Moves a place from 0 to 1 closer to the middle.
fn to_middle(place: f32) -> f32 {
    if place > 0.5 {
        (place * 2.0 - 1.0).powi(3) * 0.5 + 0.5
    } else {
        (1.0 - (1.0 - place * 2.0).powi(3)) * 0.5
    }
}

/// The triangles between [`composite_points`].
pub(crate) fn composite_triangles() -> Vec<u16> {
    let mut triangles = Vec::new();
    for row in (0..DOWN - 1).filter(|row| *row != DOWN / 2 - 1) {
        for column in (0..ACROSS - 1).filter(|column| *column != ACROSS / 2 - 1) {
            let is_left = column < ACROSS / 2;
            let is_top = row < DOWN / 2;
            let at = row * ACROSS + column;
            let [a, b, c, d] = [at, at + 1, at + ACROSS + 1, at + ACROSS];
            // The cuts run towards the middle, so that the angle is right along them.
            let corners = if is_left == is_top {
                [d, a, b, b, c, d]
            } else {
                [a, b, c, c, d, a]
            };
            triangles.extend(corners.map(|corner| corner as u16));
        }
    }
    triangles
}

/// How the last picture moves at a point of the warp grid.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Motion {
    pub(crate) zoom: f32,
    pub(crate) zoom_exponent: f32,
    pub(crate) rotation: f32,
    pub(crate) warp: f32,
    pub(crate) centre: [f32; 2],
    pub(crate) push: [f32; 2],
    pub(crate) stretch: [f32; 2],
}

/// The waves that `warp` lays over a picture, which change with time.
#[derive(Debug, Clone, Copy)]
pub(crate) struct Ripples {
    time: f32,
    scale: f32,
    waves: [f32; 4],
}

impl Ripples {
    /// `time` is in seconds, at the speed the preset wants.
    pub(crate) fn new(time: f32, scale: f32) -> Self {
        Self {
            time,
            scale: 1.0 / scale,
            waves: [
                11.68 + 4.0 * (time * 1.413 + 10.0).cos(),
                8.77 + 3.0 * (time * 1.113 + 7.0).cos(),
                10.54 + 3.0 * (time * 1.233 + 3.0).cos(),
                11.49 + 4.0 * (time * 0.933 + 5.0).cos(),
            ],
        }
    }

    fn at(&self, [x, y]: [f32; 2]) -> [f32; 2] {
        let (time, scale, f) = (self.time, self.scale, self.waves);
        let across = (time * 0.333 + scale * (x * f[0] - y * f[3])).sin()
            + (time * 0.753 - scale * (x * f[1] - y * f[2])).cos();
        let down = (time * 0.375 - scale * (x * f[2] + y * f[1])).cos()
            + (time * 0.825 + scale * (x * f[0] + y * f[3])).sin();
        [across, down]
    }
}

impl Motion {
    /// Which place of the last picture is seen at a point.
    pub(crate) fn source(&self, point: &Point, aspect: Aspect, ripples: &Ripples) -> [f32; 2] {
        let zoom = if self.zoom_exponent == 1.0 {
            self.zoom
        } else {
            let power = self.zoom_exponent.powf(point.radius * 2.0 - 1.0);
            self.zoom.powf(power)
        };
        let ([x, y], [centre_x, centre_y]) = (point.at, self.centre);
        let mut u = x * aspect.x * 0.5 / zoom + 0.5;
        let mut v = -y * aspect.y * 0.5 / zoom + 0.5;
        u = (u - centre_x) / self.stretch[0] + centre_x;
        v = (v - centre_y) / self.stretch[1] + centre_y;
        if self.warp != 0.0 {
            let [across, down] = ripples.at(point.at);
            u += self.warp * 0.0035 * across;
            v += self.warp * 0.0035 * down;
        }
        if self.rotation != 0.0 {
            let (sin, cos) = self.rotation.sin_cos();
            let (across, down) = (u - centre_x, v - centre_y);
            u = across * cos - down * sin + centre_x;
            v = across * sin + down * cos + centre_y;
        }
        u -= self.push[0];
        v -= self.push[1];
        [(u - 0.5) / aspect.x + 0.5, (v - 0.5) / aspect.y + 0.5]
    }
}

/// Which place of the last picture is seen at `x` and `y`, from 0 to 1 to the right and up, on a
/// warp grid. None is outside of it.
pub(crate) fn source_at(sources: &[[f32; 2]], x: f32, y: f32) -> Option<[f32; 2]> {
    let (across, up) = (x * COLUMNS as f32, y * ROWS as f32);
    let (column, row) = (across as usize, up as usize);
    if across < 0.0 || up < 0.0 || column >= COLUMNS || row >= ROWS {
        return None;
    }
    let (right, above) = (across - column as f32, up - row as f32);
    let at = row * (COLUMNS + 1) + column;
    let mut source = [0.0; 2];
    for (corner, part) in [
        (at, (1.0 - right) * (1.0 - above)),
        (at + 1, right * (1.0 - above)),
        (at + COLUMNS + 1, (1.0 - right) * above),
        (at + COLUMNS + 2, right * above),
    ] {
        let corner = sources.get(corner)?;
        source[0] += corner[0] * part;
        source[1] += corner[1] * part;
    }
    Some(source)
}

#[cfg(test)]
mod tests {
    use super::*;

    const STILL: Motion = Motion {
        zoom: 1.0,
        zoom_exponent: 1.0,
        rotation: 0.0,
        warp: 0.0,
        centre: [0.5, 0.5],
        push: [0.0, 0.0],
        stretch: [1.0, 1.0],
    };

    fn sources(motion: Motion, aspect: Aspect) -> Vec<[f32; 2]> {
        let ripples = Ripples::new(1.0, 1.0);
        let points = warp_points(aspect);
        points
            .iter()
            .map(|point| motion.source(point, aspect, &ripples))
            .collect()
    }

    fn assert_near(a: [f32; 2], b: [f32; 2]) {
        let near = (a[0] - b[0]).abs() < 1e-4 && (a[1] - b[1]).abs() < 1e-4;
        assert!(near, "{a:?} {b:?}");
    }

    #[test]
    fn a_still_picture_stays_where_it_is() {
        let wide = Aspect::of(1600.0, 900.0);
        let sources = sources(STILL, wide);
        assert_near(sources[0], [0.0, 1.0]);
        assert_near(sources[POINTS - 1], [1.0, 0.0]);
        assert_near(source_at(&sources, 0.3, 0.8).expect("a place"), [0.3, 0.2]);
        assert!(source_at(&sources, 1.1, 0.5).is_none());
        assert!(source_at(&sources, f32::NAN, 0.5).is_some());
    }

    #[test]
    fn motions_do_what_they_say() {
        let square = Aspect::of(100.0, 100.0);
        let corner = |motion| sources(motion, square)[POINTS - 1];
        assert_near(corner(Motion { zoom: 2.0, ..STILL }), [0.75, 0.25]);
        let push = [0.1, 0.0];
        assert_near(corner(Motion { push, ..STILL }), [0.9, 0.0]);
        let rotation = PI / 2.0;
        assert_near(corner(Motion { rotation, ..STILL }), [1.0, 1.0]);
        let stretch = [2.0, 1.0];
        assert_near(corner(Motion { stretch, ..STILL }), [0.75, 0.0]);
    }

    #[test]
    fn the_angle_does_not_jump_inside_a_triangle() {
        let points = split_points(&warp_points(Aspect::of(1600.0, 900.0)));
        let triangles = warp_triangles();
        assert_eq!(triangles.len(), COLUMNS * ROWS * 6);
        let jumps = |points: &[Point], triangles: &[u16]| {
            let angle = |at: u16| points[usize::from(at)].angle;
            let spread = |three: &[u16]| {
                let [a, b, c] = [angle(three[0]), angle(three[1]), angle(three[2])];
                a.max(b).max(c) - a.min(b).min(c)
            };
            let jumps = triangles.chunks(3).filter(|three| spread(three) > PI);
            jumps.count()
        };
        // All that is left is next to the middle point.
        assert!(jumps(&points, &triangles) <= 2);
        let points = composite_points(Aspect::of(1600.0, 900.0));
        let triangles = composite_triangles();
        assert_eq!(triangles.len(), (ACROSS - 2) * (DOWN - 2) * 6);
        assert_eq!(jumps(&points, &triangles), 0);
    }
}
