//! The names that all scripts of a preset know.

use rise_eel::{Name, Scope};

/// Time and sound of a picture, by [`Moment::NAMES`].
#[derive(Debug, Clone, Copy, Default)]
pub(crate) struct Moment(pub(crate) [f64; Moment::NAMES.len()]);

impl Moment {
    const NAMES: [&'static str; 10] = [
        "time", "fps", "frame", "progress", "bass", "mid", "treb", "bass_att", "mid_att",
        "treb_att",
    ];
}

/// Where a script has what it is given: the moment, `q1` to `q32` and `t1` to `t8`.
#[derive(Debug)]
pub(crate) struct Common {
    moment: [Name; Moment::NAMES.len()],
    given: [Name; Common::GIVEN],
    temporary: [Name; Common::TEMPORARIES],
}

impl Common {
    /// `q1` to `q32` hand numbers on from script to script.
    pub(crate) const GIVEN: usize = 32;
    /// `t1` to `t8` start each picture as the first script of a wave or shape left them.
    pub(crate) const TEMPORARIES: usize = 8;

    pub(crate) fn new(scope: &mut Scope) -> Self {
        Self {
            moment: scope.names(Moment::NAMES),
            given: std::array::from_fn(|n| scope.name(&format!("q{}", n + 1))),
            temporary: std::array::from_fn(|n| scope.name(&format!("t{}", n + 1))),
        }
    }

    pub(crate) fn set_moment(&self, scope: &mut Scope, moment: &Moment) {
        for (name, value) in self.moment.iter().zip(moment.0) {
            scope.set(*name, value);
        }
    }

    pub(crate) fn set_given(&self, scope: &mut Scope, given: &[f64; Self::GIVEN]) {
        for (name, value) in self.given.iter().zip(given) {
            scope.set(*name, *value);
        }
    }

    pub(crate) fn set(
        &self,
        scope: &mut Scope,
        moment: &Moment,
        given: &[f64; Self::GIVEN],
        temporary: &[f64; Self::TEMPORARIES],
    ) {
        self.set_moment(scope, moment);
        self.set_given(scope, given);
        for (name, value) in self.temporary.iter().zip(temporary) {
            scope.set(*name, *value);
        }
    }

    pub(crate) fn given(&self, scope: &Scope) -> [f64; Self::GIVEN] {
        self.given.map(|name| scope.get(name))
    }

    pub(crate) fn temporaries(&self, scope: &Scope) -> [f64; Self::TEMPORARIES] {
        self.temporary.map(|name| scope.get(name))
    }
}

/// What a script came to, if it is allowed. What is no number becomes `least`, as `clamp` would not
/// have it.
pub(crate) fn within(value: f32, least: f32, most: f32) -> f32 {
    if value.is_nan() {
        least
    } else {
        value.clamp(least, most)
    }
}
