//! What the easel of any system is told. Each system has one of its own in `sys`, which holds the
//! pictures and puts them on the page.

/// What is behind a picture.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Backdrop {
    /// Nothing shows through.
    Black,
    /// The darker a part of the picture is, the more of what is behind it shows.
    ByBrightness,
    /// The picture says for itself how solid each part is.
    Own,
}

/// How the last two pictures are put on the page.
#[derive(Debug, Clone, Copy)]
pub(crate) struct Look {
    /// How far the first has turned into the second, from 0 to 1.
    pub part: f32,
    pub brightness: f32,
    pub backdrop: Backdrop,
    /// Whether it gets the colours that the listener chose.
    pub is_tinted: bool,
    /// Whether the pictures start with their bottom row.
    pub is_upside_down: bool,
}
