pub const MINIMUM_WINDOW_WIDTH: f64 = 480.0;
pub const MINIMUM_WINDOW_HEIGHT: f64 = 320.0;
pub const DOCK_BREAKPOINT: f64 = 760.0;
pub const MINIMUM_SIDEBAR_WIDTH: f64 = 200.0;
pub const MINIMUM_CONTENT_WIDTH: f64 = 260.0;
pub const WIDE_SIDEBAR_MINIMUM: f64 = 240.0;
pub const MAXIMUM_SIDEBAR_WIDTH: f64 = 720.0;

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct PlayerPageMetrics {
    pub compact_layout: u8,
    pub page_padding: f64,
    pub horizontal_margin: f64,
    pub music_margin: f64,
    pub controls_padding: f64,
    pub card_margin: f64,
    pub subtitle_side_margin: f64,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ControlsRevealInput {
    pub has_media: u8,
    pub is_playing: u8,
    pub controls_show_when_paused: u8,
    pub pointer_inside: u8,
    pub leaving: u8,
    pub active: u8,
    pub keyboard_controls: u8,
    pub touch_controls: u8,
    pub keyboard_focus: u8,
    pub open_flyouts: i32,
    pub scrubbing: u8,
    pub show_properties: u8,
    pub is_busy: u8,
    pub has_error: u8,
}

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ControlsSurfaceAction {
    Keep = 0,
    Reveal = 1,
    Hide = 2,
    None = 3,
    Collapse = 4,
}

pub fn clamp_sidebar_width(requested: f64, window_width: f64) -> f64 {
    if window_width <= 0.0 {
        return requested.clamp(WIDE_SIDEBAR_MINIMUM, MAXIMUM_SIDEBAR_WIDTH);
    }
    if window_width >= DOCK_BREAKPOINT {
        let max = WIDE_SIDEBAR_MINIMUM.max(MAXIMUM_SIDEBAR_WIDTH.min(window_width - 420.0));
        return requested.clamp(WIDE_SIDEBAR_MINIMUM, max);
    }
    let minimum = WIDE_SIDEBAR_MINIMUM.min(MINIMUM_SIDEBAR_WIDTH.max(window_width - MINIMUM_CONTENT_WIDTH));
    let maximum = minimum.max(MAXIMUM_SIDEBAR_WIDTH.min(window_width - MINIMUM_CONTENT_WIDTH));
    requested.clamp(minimum, maximum)
}

pub fn player_page_metrics(window_width: f64, column_width: f64) -> PlayerPageMetrics {
    let width = if column_width > 0.0 { column_width } else { window_width };
    let compact = window_width < 640.0 || width < 420.0;
    PlayerPageMetrics {
        compact_layout: u8::from(compact),
        page_padding: if width < 340.0 { 8.0 } else { 16.0 },
        horizontal_margin: if width < 340.0 { 8.0 } else { 16.0 },
        music_margin: (width * 0.04).clamp(8.0, 24.0),
        controls_padding: if compact { 10.0 } else { 16.0 },
        card_margin: if width < 360.0 { 8.0 } else { 20.0 },
        subtitle_side_margin: if width < 360.0 { 8.0 } else { 24.0 },
    }
}

pub fn detail_artwork_size(content_width: f64) -> f64 {
    if content_width < 420.0 {
        112.0
    } else if content_width < 560.0 {
        144.0
    } else {
        180.0
    }
}

pub fn should_reveal_controls(input: ControlsRevealInput) -> bool {
    if input.has_media == 0 {
        return true;
    }
    if input.controls_show_when_paused != 0 && input.is_playing == 0 {
        return true;
    }
    if input.active != 0 && input.pointer_inside != 0 {
        return true;
    }
    if input.leaving != 0 {
        return true;
    }
    if input.active != 0 && (input.keyboard_controls != 0 || input.touch_controls != 0) {
        return true;
    }
    input.keyboard_focus != 0
        || input.open_flyouts > 0
        || input.scrubbing != 0
        || input.show_properties != 0
        || input.is_busy != 0
        || input.has_error != 0
}

pub fn decide_controls_surface(
    has_media: bool,
    reveal: bool,
    surface_visible: bool,
    hiding: bool,
) -> ControlsSurfaceAction {
    if has_media && reveal {
        return if surface_visible && !hiding {
            ControlsSurfaceAction::Keep
        } else {
            ControlsSurfaceAction::Reveal
        };
    }
    if has_media && surface_visible {
        return if hiding {
            ControlsSurfaceAction::None
        } else {
            ControlsSurfaceAction::Hide
        };
    }
    ControlsSurfaceAction::Collapse
}

#[inline]
pub fn window_hover_is_inside(
    point_x: i32,
    point_y: i32,
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
) -> bool {
    point_x >= left && point_x < right && point_y >= top && point_y < bottom
}

#[inline]
pub fn window_hover_within_leave_grace(left_timestamp: i64, now: i64, grace_ticks: i64) -> bool {
    left_timestamp != 0 && now - left_timestamp < grace_ticks
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct SeekToolTipPosition {
    pub left: f64,
    pub top: f64,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct PlayerArtworkSizes {
    pub artwork: f64,
    pub compact_artwork: f64,
    pub info_max_width: f64,
    pub compact_card_max_width: f64,
}

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum MusicInfoPlacement {
    Beside = 0,
    Below = 1,
    ArtworkOnly = 2,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MusicNowPlayingLayoutResult {
    pub placement: MusicInfoPlacement,
    pub artwork_size: f64,
    pub info_max_width: f64,
    pub column_spacing: f64,
    pub row_spacing: f64,
}

#[inline]
pub fn controls_lift_compact_card(revealed: bool, controls_height: f64, lift_gap: f64) -> f64 {
    if revealed { -(controls_height + lift_gap) } else { 0.0 }
}

#[inline]
pub fn controls_lift_music_card(revealed: bool, seek_slider_height: f64) -> f64 {
    if revealed { -(seek_slider_height * 0.5) } else { 0.0 }
}

#[inline]
pub fn controls_lift_should_animate(target: f64, last: f64) -> bool {
    last.is_nan() || (target - last).abs() > 0.5
}

#[inline]
pub fn place_seek_tooltip(
    slider_origin_x: f64,
    slider_origin_y: f64,
    slider_x: f64,
    tip_width: f64,
    tip_height: f64,
    window_width: f64,
) -> SeekToolTipPosition {
    const MARGIN: f64 = 8.0;
    const GAP: f64 = 6.0;
    let max_left = MARGIN.max(window_width - tip_width - MARGIN);
    let left = (slider_origin_x + slider_x - tip_width * 0.5).clamp(MARGIN, max_left);
    let top = MARGIN.max(slider_origin_y - tip_height - GAP);
    SeekToolTipPosition { left, top }
}

#[inline]
pub fn calculate_player_artwork_sizes(window_width: f64, window_height: f64) -> PlayerArtworkSizes {
    let artwork = (window_width * 0.34).min(window_height * 0.45).clamp(112.0, 360.0);
    let compact_artwork = (window_width * 0.12).min(window_height * 0.16).clamp(56.0, 128.0);
    PlayerArtworkSizes {
        artwork,
        compact_artwork,
        info_max_width: (window_width - artwork - 104.0).clamp(140.0, 560.0),
        compact_card_max_width: 100.0_f64.max(620.0_f64.min(window_width - 40.0)),
    }
}

pub fn calculate_music_now_playing_layout(
    left_area_width: f64,
    available_height: f64,
    natural_info_width: f64,
    stacked_info_height: f64,
) -> MusicNowPlayingLayoutResult {
    const MIN_SIDE_ARTWORK: f64 = 130.0;
    const MIN_STACKED_ARTWORK: f64 = 100.0;
    const MIN_ARTWORK_ONLY: f64 = 80.0;
    const SIDE_GAP: f64 = 24.0;
    const STACK_GAP: f64 = 14.0;
    const MIN_INFO_WIDTH: f64 = 220.0;
    const MIN_WIDTH_FOR_STACK: f64 = 140.0;

    let desired_side_info = natural_info_width
        .max(MIN_INFO_WIDTH)
        .min(MIN_INFO_WIDTH.max(left_area_width * 0.52));
    if left_area_width >= MIN_SIDE_ARTWORK + SIDE_GAP + desired_side_info && available_height >= 150.0 {
        let size = (left_area_width - desired_side_info - SIDE_GAP)
            .min(available_height * 0.72)
            .clamp(MIN_SIDE_ARTWORK, 320.0);
        return MusicNowPlayingLayoutResult {
            placement: MusicInfoPlacement::Beside,
            artwork_size: size,
            info_max_width: 120.0_f64.max(left_area_width - size - SIDE_GAP),
            column_spacing: SIDE_GAP,
            row_spacing: 0.0,
        };
    }

    let remaining_for_artwork = available_height - stacked_info_height - STACK_GAP;
    if remaining_for_artwork >= MIN_STACKED_ARTWORK && left_area_width >= MIN_WIDTH_FOR_STACK {
        let size = left_area_width
            .min(remaining_for_artwork)
            .clamp(MIN_STACKED_ARTWORK, 260.0);
        return MusicNowPlayingLayoutResult {
            placement: MusicInfoPlacement::Below,
            artwork_size: size,
            info_max_width: left_area_width,
            column_spacing: 0.0,
            row_spacing: STACK_GAP,
        };
    }

    let fallback = left_area_width.min(available_height).clamp(MIN_ARTWORK_ONLY, 260.0);
    MusicNowPlayingLayoutResult {
        placement: MusicInfoPlacement::ArtworkOnly,
        artwork_size: fallback,
        info_max_width: left_area_width,
        column_spacing: 0.0,
        row_spacing: 0.0,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clamps_sidebar_and_computes_metrics() {
        assert_eq!(clamp_sidebar_width(500.0, 900.0), 480.0);
        assert_eq!(detail_artwork_size(380.0), 112.0);
        assert_eq!(detail_artwork_size(500.0), 144.0);
        assert_eq!(detail_artwork_size(700.0), 180.0);
    }

    #[test]
    fn controls_surface_decisions() {
        assert_eq!(decide_controls_surface(true, true, false, false), ControlsSurfaceAction::Reveal);
        assert_eq!(decide_controls_surface(true, true, true, false), ControlsSurfaceAction::Keep);
        assert_eq!(decide_controls_surface(true, false, true, false), ControlsSurfaceAction::Hide);
        assert_eq!(decide_controls_surface(false, false, true, false), ControlsSurfaceAction::Collapse);
    }

    #[test]
    fn lift_tooltip_and_now_playing_layout() {
        assert_eq!(controls_lift_compact_card(true, 48.0, 12.0), -60.0);
        assert_eq!(controls_lift_music_card(true, 20.0), -10.0);
        let tip = place_seek_tooltip(10.0, 200.0, 5.0, 60.0, 24.0, 400.0);
        assert_eq!(tip.left, 8.0);
        assert_eq!(tip.top, 170.0);
        let sizes = calculate_player_artwork_sizes(1000.0, 800.0);
        assert_eq!(sizes.artwork, 340.0);
        let np = calculate_music_now_playing_layout(600.0, 400.0, 250.0, 80.0);
        assert_eq!(np.placement, MusicInfoPlacement::Beside);
    }
}
