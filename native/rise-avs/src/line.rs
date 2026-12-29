//! Lines, drawn exactly as AVS did: without their last pixel, and a wide line is a row of upright or
//! level strokes.

use crate::blend::Mix;
use crate::frame::Frame;

pub(crate) fn draw(
    frame: &mut Frame<'_>,
    from: (i32, i32),
    to: (i32, i32),
    colour: u32,
    line_width: i32,
) {
    let line_width = line_width.clamp(1, 255);
    let mix = frame.pen.mix;
    let across = (to.0 - from.0).abs();
    let down = (to.1 - from.1).abs();
    let longest = across.max(down).min((frame.width + frame.height) as i32) + 1;
    if !frame.may_draw((longest * line_width) as usize) {
        return;
    }
    if across == 0 {
        let left = from.0 - line_width / 2;
        let (_, height) = frame.sides();
        for y in from.1.min(to.1).max(0)..from.1.max(to.1).min(height - 1) {
            frame.row(y, left, left + line_width, colour, mix);
        }
    } else if down == 0 {
        let top = from.1 - line_width / 2;
        let (width, height) = frame.sides();
        let (left, right) = (from.0.min(to.0), from.0.max(to.0).min(width - 1));
        for y in top.max(0)..(top + line_width).min(height) {
            frame.row(y, left, right, colour, mix);
        }
    } else if down <= across {
        flat(frame, from, to, colour, line_width);
    } else {
        steep(frame, from, to, colour, line_width);
    }
}

/// Goes along the longer way, and says when to take a step along the other.
struct Steps {
    error: i32,
    straight: i32,
    turn: i32,
    step: i32,
}

impl Steps {
    fn new(long: i32, short: i32, step: i32) -> Self {
        let error = 2 * short - long;
        Self {
            error,
            straight: 2 * short,
            turn: error - long,
            step,
        }
    }

    #[inline(always)]
    fn next(&mut self) -> i32 {
        if self.error < 0 {
            self.error += self.straight;
            0
        } else {
            self.error += self.turn;
            self.step
        }
    }
}

/// How far the shorter way has gone after `skipped` steps of the longer one.
fn after(skipped: i32, short: i32, long: i32) -> i32 {
    (i64::from(skipped) * i64::from(short) / i64::from(long)) as i32
}

fn flat(
    frame: &mut Frame<'_>,
    mut from: (i32, i32),
    mut to: (i32, i32),
    colour: u32,
    line_width: i32,
) {
    if to.0 < from.0 {
        std::mem::swap(&mut from, &mut to);
    }
    let (width, height) = frame.sides();
    let (across, down) = (to.0 - from.0, (to.1 - from.1).abs());
    let mut steps = Steps::new(across, down, (to.1 - from.1).signum());
    let (mut x, mut y) = (from.0, from.1 - line_width / 2);
    if x < 0 {
        y += steps.step * after(-x, down, across);
        x = 0;
    }
    let mix = frame.pen.mix;
    for x in x..to.0.min(width) {
        if line_width == 1 {
            if (0..height).contains(&y) {
                put(frame, x, y, colour, mix);
            }
        } else {
            for y in y.max(0)..(y + line_width).min(height) {
                put(frame, x, y, colour, mix);
            }
        }
        y += steps.next();
    }
}

fn steep(
    frame: &mut Frame<'_>,
    mut from: (i32, i32),
    mut to: (i32, i32),
    colour: u32,
    line_width: i32,
) {
    if to.1 < from.1 {
        std::mem::swap(&mut from, &mut to);
    }
    let (width, height) = frame.sides();
    let (across, down) = ((to.0 - from.0).abs(), to.1 - from.1);
    let mut steps = Steps::new(down, across, (to.0 - from.0).signum());
    let (mut x, mut y) = (from.0 - line_width / 2, from.1);
    if y < 0 {
        x += steps.step * after(-y, across, down);
        y = 0;
    }
    let mix = frame.pen.mix;
    for y in y..to.1.min(height) {
        for x in x.max(0)..(x + line_width).min(width) {
            put(frame, x, y, colour, mix);
        }
        x += steps.next();
    }
}

#[inline(always)]
fn put(frame: &mut Frame<'_>, x: i32, y: i32, colour: u32, mix: Mix) {
    let at = y as usize * frame.width + x as usize;
    if let Some(pixel) = frame.image.get_mut(at) {
        *pixel = mix.one(*pixel, colour);
    }
}
