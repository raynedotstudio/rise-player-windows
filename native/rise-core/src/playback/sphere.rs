//! Looking around a 360° video.

use serde::{Deserialize, Serialize};

const NARROWEST: f64 = 30.0;
const WIDEST: f64 = 120.0;
/// Just short of straight up or down, where the picture would turn over.
const STEEPEST: f64 = 89.5;

/// Where the viewer looks and how wide they see, in degrees.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct View {
    pub yaw: f64,
    pub pitch: f64,
    pub fov: f64,
}

impl View {
    /// After the picture was dragged by `across` and `down` on a surface of this size. It follows
    /// the pointer, so dragging it right looks left.
    pub fn dragged(self, across: f64, down: f64, width: f64, height: f64) -> Self {
        let yaw = self.yaw - across * self.fov / width.max(1.0);
        let pitch = self.pitch + down * self.fov / height.max(1.0);
        Self {
            yaw: (yaw + 180.0).rem_euclid(360.0) - 180.0,
            pitch: pitch.clamp(-STEEPEST, STEEPEST),
            ..self
        }
    }

    /// Sees `degrees` more, or less when negative.
    pub fn widened(self, degrees: f64) -> Self {
        Self {
            fov: (self.fov + degrees).clamp(NARROWEST, WIDEST),
            ..self
        }
    }

    /// Options for the mpv360 shader, which takes radians.
    pub fn shader_options(self) -> String {
        format!(
            "mpv360/fov={:.6},mpv360/yaw={:.6},mpv360/pitch={:.6},mpv360/roll=0,\
             mpv360/input_projection=0,mpv360/eye=0,mpv360/sampling=0",
            self.fov.to_radians(),
            self.yaw.to_radians(),
            self.pitch.to_radians()
        )
    }
}

#[cfg(test)]
mod tests {
    use super::View;

    const FRONT: View = View {
        yaw: 0.0,
        pitch: 0.0,
        fov: 90.0,
    };

    #[test]
    fn the_picture_follows_the_pointer() {
        let view = FRONT.dragged(100.0, 50.0, 1000.0, 500.0);
        assert_eq!((view.yaw, view.pitch), (-9.0, 9.0));
        // A surface that is not laid out yet has no size.
        assert!(FRONT.dragged(1.0, 1.0, 0.0, 0.0).yaw.is_finite());
    }

    #[test]
    fn a_view_goes_round_but_not_over() {
        assert_eq!(FRONT.dragged(-190.0, 0.0, 90.0, 90.0).yaw, -170.0);
        assert_eq!(FRONT.dragged(190.0, 0.0, 90.0, 90.0).yaw, 170.0);
        assert_eq!(FRONT.dragged(0.0, 500.0, 90.0, 90.0).pitch, 89.5);
        assert_eq!(FRONT.dragged(0.0, -500.0, 90.0, 90.0).pitch, -89.5);
    }

    #[test]
    fn a_view_is_only_so_narrow_or_wide() {
        assert_eq!(FRONT.widened(-1000.0).fov, 30.0);
        assert_eq!(FRONT.widened(1000.0).fov, 120.0);
    }

    #[test]
    fn the_shader_takes_radians() {
        let options = FRONT.shader_options();
        assert!(options.starts_with("mpv360/fov=1.570796,mpv360/yaw=0.000000,"));
        assert!(options.contains(",mpv360/roll=0,mpv360/input_projection=0,"));
    }
}
