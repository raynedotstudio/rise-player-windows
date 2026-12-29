//! All effects, and which one a number or a name in a preset means.

mod buffers;
mod colours;
mod convolution;
mod dots;
mod filters;
mod grids;
mod scopes;
mod shapes;
mod text;
mod textures;
mod warps;

use crate::bytes::Bytes;
use crate::frame::Frame;

/// One step of a preset, which changes the image or what is drawn after it.
pub(crate) trait Effect: Send {
    fn draw(&mut self, frame: &mut Frame<'_>);
}

/// The number of the first effect that is known by its name.
pub(crate) const FIRST_NAMED: i32 = 16384;

/// The effects that AVS knew by a number. None when it draws nothing here.
pub(crate) fn numbered(number: i32, bytes: Bytes<'_>) -> Option<Box<dyn Effect>> {
    Some(match number {
        0 => Box::new(shapes::Simple::read(bytes)),
        1 => Box::new(dots::DotPlane::read(bytes)),
        2 => Box::new(shapes::Star::read(bytes)),
        3 => Box::new(colours::FadeOut::read(bytes)),
        4 => Box::new(warps::Zoom::read(bytes)),
        5 => Box::new(colours::BeatClear::read(bytes)),
        6 => Box::new(filters::Blur::read(bytes)),
        7 => Box::new(shapes::BassSpin::read(bytes)),
        8 => Box::new(dots::Particle::read(bytes)),
        9 => Box::new(warps::TurnZoom::read(bytes)),
        11 => Box::new(colours::ColourFade::read(bytes)),
        12 => Box::new(colours::ColourClip::read(bytes)),
        13 => Box::new(shapes::TurningStars::read(bytes)),
        14 => Box::new(shapes::Ring::read(bytes)),
        15 => Box::new(warps::Movement::read(bytes)),
        16 => Box::new(warps::Scatter::read(bytes)),
        17 => Box::new(dots::DotGrid::read(bytes)),
        18 => Box::new(buffers::BufferSave::read(bytes)),
        19 => Box::new(dots::DotFountain::read(bytes)),
        20 => Box::new(filters::Water::read(bytes)),
        22 => Box::new(colours::Brightness::read(bytes)),
        23 => Box::new(colours::Interleave::read(bytes)),
        24 => Box::new(colours::Grain::read(bytes)),
        25 => Box::new(colours::Clear::read(bytes)),
        26 => Box::new(warps::Mirror::read(bytes)),
        27 => Box::new(dots::Starfield::read(bytes)),
        28 => Box::new(text::Text::read(bytes)),
        29 => Box::new(filters::Bump::read(bytes)),
        30 => Box::new(warps::Mosaic::read(bytes)),
        31 => Box::new(warps::WaterDrops::read(bytes)),
        33 => Box::new(buffers::CustomBeats::read(bytes)),
        35 => Box::new(warps::Distances::read(bytes)),
        36 => Box::new(scopes::SuperScope::read(bytes)),
        37 => Box::new(colours::Invert::read(bytes)),
        38 => Box::new(colours::UniqueTone::read(bytes)),
        39 => Box::new(scopes::TimeScope::read(bytes)),
        40 => Box::new(buffers::RenderMode::read(bytes)),
        41 => Box::new(grids::Interferences::read(bytes)),
        42 => Box::new(grids::DynamicShift::read(bytes)),
        43 => Box::new(grids::DynamicMovement::read(bytes)),
        44 => Box::new(colours::FastBrightness::read(bytes)),
        45 => Box::new(colours::ColourModifier::read(bytes)),
        // Plug-ins of other players, comments, films and pictures.
        _ => return None,
    })
}

/// The effects that were in files of their own. None when it is not known.
pub(crate) fn named(name: &str, bytes: Bytes<'_>) -> Option<Box<dyn Effect>> {
    Some(match name {
        // These became a part of AVS later.
        "Winamp Brightness APE v1" => return numbered(22, bytes),
        "Winamp Interleave APE v1" => return numbered(23, bytes),
        "Winamp Grain APE v1" => return numbered(24, bytes),
        "Winamp ClearScreen APE v1" => return numbered(25, bytes),
        "Nullsoft MIRROR v1" => return numbered(26, bytes),
        "Winamp Starfield v1" => return numbered(27, bytes),
        "Winamp Text v1" => return numbered(28, bytes),
        "Winamp Bump v1" => return numbered(29, bytes),
        "Winamp Mosaic v1" => return numbered(30, bytes),
        "Winamp Interf APE v1" => return numbered(41, bytes),
        "Channel Shift" => Box::new(colours::ChannelShift::read(bytes)),
        "Color Reduction" => Box::new(colours::ColourReduction::read(bytes)),
        "Multiplier" => Box::new(colours::Multiplier::read(bytes)),
        "Color Map" => Box::new(colours::ColourMap::read(bytes)),
        "Jheriko : MULTIFILTER" => Box::new(colours::MultiFilter::read(bytes)),
        "Trans: Normalise" => Box::new(colours::Normalise::read(bytes)),
        "Holden03: Convolution Filter" => Box::new(convolution::Convolution::read(bytes)),
        "Holden04: Video Delay" => Box::new(buffers::VideoDelay::read(bytes)),
        "Holden05: Multi Delay" => Box::new(buffers::MultiDelay::read(bytes)),
        "Virtual Effect: Addborders" => Box::new(buffers::Borders::read(bytes)),
        "Jheriko: Global" => Box::new(grids::GlobalScripts::read(bytes)),
        "Render: Triangle" => Box::new(scopes::Triangles::read(bytes)),
        "Texer" => Box::new(textures::Texer::read(bytes)),
        "Acko.net: Texer II" => Box::new(textures::TexerTwo::read(bytes)),
        _ => return None,
    })
}
