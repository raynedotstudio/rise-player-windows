//! The scripts of an effect.

use rise_eel::{Name, Scope, Script};

use crate::frame::Frame;

/// The names all effects with scripts know, and what they run and when.
pub(crate) struct Code {
    pub scope: Scope,
    init: Script,
    frame: Script,
    beat: Script,
    point: Script,
    has_begun: bool,
}

/// The texts of the scripts.
#[derive(Default, Clone, Copy)]
pub(crate) struct Texts<'a> {
    pub init: &'a str,
    pub frame: &'a str,
    pub beat: &'a str,
    pub point: &'a str,
}

impl<'a> Texts<'a> {
    /// In the order most effects have them.
    pub fn point_first([point, frame, beat, init]: &'a [String; 4]) -> Self {
        Self {
            init,
            frame,
            beat,
            point,
        }
    }

    pub fn point_last([init, frame, beat, point]: &'a [String; 4]) -> Self {
        Self {
            init,
            frame,
            beat,
            point,
        }
    }
}

impl Code {
    pub fn new(texts: Texts<'_>) -> Self {
        let mut scope = Scope::default();
        Self {
            init: scope.read(texts.init),
            frame: scope.read(texts.frame),
            beat: scope.read(texts.beat),
            point: scope.read(texts.point),
            scope,
            has_begun: false,
        }
    }

    pub fn names<const N: usize>(&mut self, names: [&str; N]) -> [Name; N] {
        self.scope.names(names)
    }

    #[inline]
    pub fn get(&self, name: Name) -> f64 {
        self.scope.get(name)
    }

    #[inline]
    pub fn set(&mut self, name: Name, value: f64) {
        self.scope.set(name, value);
    }

    pub fn has_points(&self) -> bool {
        !self.point.is_empty()
    }

    /// Runs what is run once, unless it has been.
    pub fn begin(&mut self, frame: &mut Frame<'_>) {
        if !self.has_begun {
            self.has_begun = true;
            self.scope.run(&self.init, frame.shared);
        }
    }

    pub fn begin_again(&mut self) {
        self.has_begun = false;
    }

    pub fn frame(&mut self, frame: &mut Frame<'_>) {
        self.scope.run(&self.frame, frame.shared);
    }

    pub fn beat(&mut self, frame: &mut Frame<'_>) {
        if frame.is_beat {
            self.scope.run(&self.beat, frame.shared);
        }
    }

    /// All that comes before the points.
    pub fn step(&mut self, frame: &mut Frame<'_>) {
        self.begin(frame);
        self.frame(frame);
        self.beat(frame);
    }

    #[inline]
    pub fn point(&mut self, frame: &mut Frame<'_>) {
        self.scope.run(&self.point, frame.shared);
    }
}
