//! What the listener changes about how presets look, whichever preset it is.

use crate::mesh::Motion;

/// Without any changes, presets look as they were made.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Adjust {
    /// How strongly presets follow the sound.
    pub sensitivity: f32,
    /// How much larger each picture is than the one before. The preset's own zoom comes on top.
    pub zoom: f32,
    /// How far each picture is turned, in radians.
    pub turn: f32,
    /// How strong the waves over the picture are.
    pub warp: f32,
}

impl Default for Adjust {
    fn default() -> Self {
        Self {
            sensitivity: 1.0,
            zoom: 1.0,
            turn: 0.0,
            warp: 1.0,
        }
    }
}

impl Adjust {
    pub(crate) fn motion(&self, mut motion: Motion) -> Motion {
        if *self == Self::default() {
            return motion;
        }
        motion.zoom *= self.zoom;
        motion.rotation += self.turn;
        motion.warp *= self.warp;
        motion
    }

    /// How loud something is next to what is usual, which is 1.
    pub(crate) fn loudness(&self, relative: f32) -> f32 {
        (1.0 + (relative - 1.0) * self.sensitivity).max(0.0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const MOTION: Motion = Motion {
        zoom: 1.1,
        zoom_exponent: 1.0,
        rotation: 0.02,
        warp: 0.5,
        centre: [0.5; 2],
        push: [0.01, 0.0],
        stretch: [1.0; 2],
    };

    #[test]
    fn nothing_changes_unless_asked() {
        assert_eq!(Adjust::default().motion(MOTION), MOTION);
        assert!((Adjust::default().loudness(1.7) - 1.7).abs() < 1e-6);
    }

    #[test]
    fn changes_come_on_top_of_the_preset() {
        let adjust = Adjust {
            zoom: 1.1,
            turn: 0.01,
            warp: 2.0,
            ..Adjust::default()
        };
        let motion = adjust.motion(MOTION);
        assert!((motion.zoom - 1.21).abs() < 1e-5);
        assert!((motion.rotation - 0.03).abs() < 1e-6);
        assert!((motion.warp - 1.0).abs() < 1e-6);
    }
}
