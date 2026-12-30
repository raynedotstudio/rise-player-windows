//! The few things that are asked of a graphics card, whichever way it is spoken to.

use crate::mesh::Point;
use crate::noise::Noise;
use crate::shader::{Source, Stage, Uniform};
use crate::sketch::{Join, Vertex};
use std::fmt::{Debug, Display};

/// How many pictures a shader can read.
pub(crate) const SLOTS: usize = 16;

/// A graphics card, and what it is to do.
#[allow(private_interfaces)]
pub trait Card: Debug + Sized {
    type Problem: Debug + Display;
    /// What works out the points and the colours between them.
    type Shader: Debug;
    type Picture: Clone + Debug;
    type Sampler: Clone + Debug;
    /// Where something is drawn.
    type Target: Debug;
    /// What a shader is given. It can be written anew for every picture.
    type Numbers: Debug;
    /// Points, and the triangles between them.
    type Grid: Debug;
    /// The points of a sketch.
    type Marks: Debug;

    /// Forgets all that was set, by this or by others.
    fn reset(&self);
    fn own_shader(&self, own: Own) -> Result<Self::Shader, Self::Problem>;
    /// Makes the shaders of a preset. If one does not work, there is what `MilkDrop` draws then, and
    /// what is wrong with it.
    fn preset_shaders<const N: usize>(
        &self,
        texts: [(Stage, Option<&str>); N],
    ) -> [Made<Self::Shader>; N];
    fn sampler(&self, wraps: bool, is_smooth: bool) -> Result<Self::Sampler, Self::Problem>;
    fn noise(&self, noise: &Noise) -> Result<Self::Picture, Self::Problem>;
    /// A black one.
    fn canvas(&self, size: [u32; 2]) -> Result<Canvas<Self>, Self::Problem>;
    fn numbers(&self) -> Result<Self::Numbers, Self::Problem>;
    fn write_numbers(
        &self,
        numbers: &mut Self::Numbers,
        content: &[[f32; 4]],
    ) -> Result<(), Self::Problem>;
    /// `has_sources` is for one whose points each come from somewhere else in every picture.
    fn grid(
        &self,
        points: &[Point],
        triangles: &[u16],
        has_sources: bool,
    ) -> Result<Self::Grid, Self::Problem>;
    fn write_sources(
        &self,
        grid: &mut Self::Grid,
        sources: &[[f32; 2]],
    ) -> Result<(), Self::Problem>;
    fn marks(&self) -> Result<Self::Marks, Self::Problem>;
    fn write_marks(
        &self,
        marks: &mut Self::Marks,
        vertices: &[Vertex],
    ) -> Result<(), Self::Problem>;

    /// Makes a target black.
    fn clear(&self, target: &Self::Target);
    /// Draws on this from now on. Nothing is read any more, as it could be this.
    fn aim(&self, target: &Self::Target, size: [u32; 2]);
    fn set_blend(&self, blend: Blend);
    /// Draws like this from now on.
    fn look(&self, sight: &Sight<'_, Self>);
    fn draw_grid(&self, grid: &Self::Grid);
    fn draw_marks(&self, marks: &Self::Marks, join: Join, first: u32, count: u32);
    /// Draws on all of the target.
    fn fill(&self);
}

/// A shader with what it reads, and what is wrong.
pub(crate) type Made<S> = (Option<(S, Wants)>, Vec<String>);

/// What is drawn with, until something else is.
pub(crate) struct Sight<'a, C: Card> {
    pub(crate) shader: &'a C::Shader,
    /// For the points.
    pub(crate) corners: Option<&'a C::Numbers>,
    /// For the colours.
    pub(crate) numbers: Option<&'a C::Numbers>,
    pub(crate) pictures: &'a [Option<C::Picture>],
    pub(crate) samplers: &'a [Option<C::Sampler>],
}

/// Something that can be drawn on, and read when it is not.
#[derive(Debug)]
pub struct Canvas<C: Card> {
    pub(crate) picture: C::Picture,
    pub(crate) target: C::Target,
    pub(crate) size: [u32; 2],
}

impl<C: Card> Canvas<C> {
    pub fn target(&self) -> &C::Target {
        &self.target
    }

    pub fn size(&self) -> [u32; 2] {
        self.size
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Blend {
    /// Covers what is there.
    None,
    Opacity,
    Add,
}

/// The shaders that are not a preset's.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Own {
    PlainWarp,
    PlainComposite,
    MarkColour,
    MarkPicture,
    /// A picture on all of another.
    Copy,
    BlurAcross,
    BlurDown,
}

/// What a shader reads.
#[derive(Debug, Default)]
pub(crate) struct Wants {
    /// The numbers it starts with. Those of [`Wants::uniforms`] are replaced for every picture.
    pub(crate) registers: Vec<[f32; 4]>,
    /// What is known by a name, and its first register.
    pub(crate) uniforms: Vec<(Uniform, usize)>,
    pub(crate) pictures: Vec<Picture>,
    /// The slot of each sampler, whether it wraps and whether it is smooth.
    pub(crate) samplers: Vec<(usize, bool, bool)>,
}

/// A picture a shader reads.
#[derive(Debug)]
pub(crate) struct Picture {
    pub(crate) slot: usize,
    pub(crate) source: Source,
    pub(crate) name: String,
    pub(crate) is_cube: bool,
}

impl Wants {
    /// How many of the blurred copies are needed.
    pub(crate) fn blur_levels(&self) -> usize {
        let level = |source| match source {
            Source::Blur(level) => level + 1,
            _ => 0,
        };
        let pictures = self.pictures.iter().map(|picture| level(picture.source));
        pictures.max().unwrap_or(0)
    }
}
