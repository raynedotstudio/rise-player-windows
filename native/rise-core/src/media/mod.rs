//! Media files themselves: which formats are playable, their embedded metadata, and
//! container-level facts such as 360-degree projection and display aspect.

pub mod cover;
pub mod details;
mod disc_image;
pub mod formats;
pub mod known_tags;
pub mod source;
pub mod spherical;
pub mod tags;

/// Resolves the displayed aspect ratio from decoded dimensions and rotation, swapping width and
/// height for 90/270 degree rotations. Falls back to `reported_aspect` when dimensions are unknown.
pub fn display_aspect(width: f64, height: f64, rotation_degrees: f64, reported_aspect: f64) -> f64 {
    let quarter_turn = (rotation_degrees.rem_euclid(180.0) - 90.0).abs() < 1e-6;
    let (w, h) = if quarter_turn {
        (height, width)
    } else {
        (width, height)
    };
    if w > 0.0 && h > 0.0 {
        w / h
    } else {
        reported_aspect
    }
}

#[cfg(test)]
mod tests {
    use super::display_aspect;

    #[test]
    fn aspect_swaps_on_quarter_turns_and_falls_back_when_unknown() {
        assert!((display_aspect(1920.0, 1080.0, 0.0, 0.0) - 16.0 / 9.0).abs() < 1e-9);
        assert!((display_aspect(1920.0, 1080.0, 90.0, 0.0) - 9.0 / 16.0).abs() < 1e-9);
        assert!((display_aspect(1920.0, 1080.0, 270.0, 0.0) - 9.0 / 16.0).abs() < 1e-9);
        assert!((display_aspect(0.0, 1080.0, 0.0, 1.5) - 1.5).abs() < 1e-9);
    }
}
