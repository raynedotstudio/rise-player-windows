//! Looking around a 360° or 180° video.

use serde::{Deserialize, Serialize};

use crate::media::spherical::Layout;

const NARROWEST: f64 = 30.0;
const WIDEST: f64 = 120.0;
/// Just short of straight up or down, where the picture would turn over.
const STEEPEST: f64 = 89.5;
/// How fast a view glides: about a quarter of a second for most of the way.
const GLIDE: f64 = 12.0;
/// A view this close, in degrees, has arrived.
const ARRIVED: f64 = 0.02;

/// Where the viewer looks and how wide they see, in degrees.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct View {
    pub yaw: f64,
    pub pitch: f64,
    pub fov: f64,
    pub layout: Layout,
}

fn around(degrees: f64) -> f64 {
    (degrees + 180.0).rem_euclid(360.0) - 180.0
}

impl View {
    /// Straight ahead.
    pub fn front(layout: Layout) -> Self {
        Self {
            yaw: 0.0,
            pitch: 0.0,
            fov: 90.0,
            layout,
        }
    }

    /// Within what there is to see. A 180° video has nothing behind the viewer.
    fn kept(self) -> Self {
        let yaw = if self.layout.is_half() {
            let furthest = (90.0 - self.fov / 2.0).max(0.0);
            self.yaw.clamp(-furthest, furthest)
        } else {
            around(self.yaw)
        };
        Self {
            yaw,
            pitch: self.pitch.clamp(-STEEPEST, STEEPEST),
            fov: self.fov.clamp(NARROWEST, WIDEST),
            ..self
        }
    }

    /// Turned to the right and up by so many degrees.
    pub fn turned(self, right: f64, up: f64) -> Self {
        Self {
            yaw: self.yaw + right,
            pitch: self.pitch + up,
            ..self
        }
        .kept()
    }

    /// After the picture was dragged by `across` and `down` on a surface of this width. What is in
    /// the middle stays under the pointer, so dragging it right looks left.
    pub fn dragged(self, across: f64, down: f64, width: f64) -> Self {
        let degrees = (2.0 * (self.fov / 2.0).to_radians().tan() / width.max(1.0)).to_degrees();
        // Near straight up or down a small way across is a big turn, but not one without end.
        let turn = degrees / self.pitch.to_radians().cos().max(0.3);
        self.turned(-across * turn, down * degrees)
    }

    /// Sees `degrees` more, or less when negative.
    pub fn widened(self, degrees: f64) -> Self {
        Self {
            fov: self.fov + degrees,
            ..self
        }
        .kept()
    }

    /// Where a view that glides to `target` is after some time. It takes the short way round, and
    /// is the target once it is close to it.
    pub fn glided(self, target: Self, seconds: f64) -> Self {
        let (yaw, pitch, fov) = (
            around(target.yaw - self.yaw),
            target.pitch - self.pitch,
            target.fov - self.fov,
        );
        let left = (-GLIDE * seconds.max(0.0)).exp();
        if yaw.abs().max(pitch.abs()).max(fov.abs()) * left < ARRIVED {
            return target;
        }
        let part = 1.0 - left;
        Self {
            yaw: around(self.yaw + yaw * part),
            pitch: self.pitch + pitch * part,
            fov: self.fov + fov * part,
            layout: target.layout,
        }
    }

    /// Options for the mpv360 shader, which takes radians. Of a 3D video it shows the left eye.
    pub fn shader_options(self) -> String {
        let projection = match self.layout {
            Layout::Full => "equirectangular",
            Layout::FullTopBottom => "dual_vert_equirectangular",
            Layout::FullSideBySide => "dual_equirectangular",
            Layout::Half => "half_equirectangular",
            Layout::HalfSideBySide => "dual_half_equirectangular",
            Layout::FisheyeSideBySide => "dual_fisheye",
            Layout::Cubemap => "equiangular_cubemap",
        };
        format!(
            "mpv360/fov={:.6},mpv360/yaw={:.6},mpv360/pitch={:.6},mpv360/roll=0,\
             mpv360/input_projection={projection},mpv360/eye=left,mpv360/sampling=linear",
            self.fov.to_radians(),
            self.yaw.to_radians(),
            self.pitch.to_radians()
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn front() -> View {
        View::front(Layout::Full)
    }

    #[test]
    fn the_picture_follows_the_pointer() {
        // At 90° the edge of a surface of 1000 is 45° away, along a flat picture.
        let view = front().dragged(1.0, 1.0, 1000.0);
        assert!((view.yaw + 0.1146).abs() < 0.0001 && (view.pitch - 0.1146).abs() < 0.0001);
        let up = front().turned(0.0, 60.0).dragged(1.0, 0.0, 1000.0);
        assert!((up.yaw + 0.2292).abs() < 0.0001);
        // A surface that is not laid out yet has no size.
        assert!(front().dragged(1.0, 1.0, 0.0).yaw.is_finite());
    }

    #[test]
    fn a_view_goes_round_but_not_over() {
        assert_eq!(front().turned(190.0, 0.0).yaw, -170.0);
        assert_eq!(front().turned(-190.0, 0.0).yaw, 170.0);
        assert_eq!(front().turned(0.0, 500.0).pitch, 89.5);
        assert_eq!(front().turned(0.0, -500.0).pitch, -89.5);
    }

    #[test]
    fn a_half_has_nothing_behind() {
        let view = View::front(Layout::HalfSideBySide).turned(100.0, 0.0);
        assert_eq!(view.yaw, 45.0);
        assert_eq!(view.widened(20.0).yaw, 35.0);
        assert_eq!(view.widened(-60.0).turned(100.0, 0.0).yaw, 75.0);
    }

    #[test]
    fn a_view_is_only_so_narrow_or_wide() {
        assert_eq!(front().widened(-1000.0).fov, 30.0);
        assert_eq!(front().widened(1000.0).fov, 120.0);
    }

    #[test]
    fn a_view_glides_the_short_way_and_arrives() {
        let (from, to) = (front().turned(170.0, 0.0), front().turned(-170.0, 20.0));
        let mut view = from.glided(to, 0.016);
        assert!(view.yaw > 170.0 && view.pitch > 0.0 && view.pitch < 20.0);
        let mut frames = 1;
        while view != to {
            view = view.glided(to, 0.016);
            frames += 1;
        }
        assert!((20..60).contains(&frames), "{frames}");
        assert_eq!(from.glided(to, 0.0), from);
    }

    #[test]
    fn the_shader_takes_radians_and_the_layout() {
        let options = View::front(Layout::FullTopBottom).shader_options();
        assert!(options.starts_with("mpv360/fov=1.570796,mpv360/yaw=0.000000,"));
        assert!(options.contains(",mpv360/input_projection=dual_vert_equirectangular,"));
        // Every projection is one the shader has.
        let shader =
            include_str!("../../../../apps/Rise.Player.App/Player/Assets/Shaders/mpv360.glsl");
        for layout in [
            Layout::Full,
            Layout::FullTopBottom,
            Layout::FullSideBySide,
            Layout::Half,
            Layout::HalfSideBySide,
            Layout::FisheyeSideBySide,
            Layout::Cubemap,
        ] {
            let options = View::front(layout).shader_options();
            let (_, name) = options
                .split_once("input_projection=")
                .expect("a projection");
            let name = name.split(',').next().expect("a name");
            assert!(shader.lines().any(|line| line == name), "{name}");
        }
    }
}
