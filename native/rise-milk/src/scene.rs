//! A preset at work: runs its scripts for each picture, and says what is to be drawn.

use crate::adjust::Adjust;
use crate::blur::Range;
use crate::mesh::{self, Aspect, Motion, Point, Ripples};
use crate::preset::{Number, Numbers, Preset};
use crate::random::Random;
use crate::scripts::{within, Common, Moment};
use crate::shader::Uniform;
use crate::shapes::{self, ScriptedShape};
use crate::sketch::{byte, Sketch, Vertex};
use crate::sound::Listener;
use crate::waves::{self, Place, ScriptedWave};
use rise_eel::{Name, Scope, Script, Shared};
use std::f32::consts::TAU;

/// How long presets may think they are shown, for those that change until then.
const SHOWN_SECONDS: f64 = 21.0;

/// What a point of the warp grid can change.
const MOTION: [Number; 10] = [
    Number::Zoom,
    Number::ZoomExponent,
    Number::Rotation,
    Number::Warp,
    Number::CentreX,
    Number::CentreY,
    Number::PushX,
    Number::PushY,
    Number::StretchX,
    Number::StretchY,
];

/// When a picture is drawn, and how large it is.
#[derive(Debug, Clone, Copy)]
pub(crate) struct Frame {
    /// Since the renderer was made.
    pub(crate) count: u64,
    pub(crate) seconds: f64,
    pub(crate) fps: f32,
    pub(crate) width: u32,
    pub(crate) height: u32,
}

impl Frame {
    pub(crate) fn size(&self) -> [f32; 2] {
        [self.width as f32, self.height as f32]
    }
}

/// The scripts that hold for the whole picture.
#[derive(Debug)]
struct FrameScript {
    scope: Scope,
    common: Common,
    /// By [`Number`]. None is a number that scripts cannot change.
    names: Vec<Option<Name>>,
    /// The size of the grid and of the picture, and its aspect.
    size: [Name; 6],
    init: Script,
    script: Script,
    /// `q1` to `q32` at the start of each picture.
    given: [f64; Common::GIVEN],
}

const SIZE: [&str; 6] = ["meshx", "meshy", "pixelsx", "pixelsy", "aspectx", "aspecty"];

fn set_size(scope: &mut Scope, names: &[Name; 6], frame: &Frame, aspect: Aspect) {
    let sizes = [
        mesh::COLUMNS as f64,
        mesh::ROWS as f64,
        f64::from(frame.width),
        f64::from(frame.height),
        1.0 / f64::from(aspect.x),
        1.0 / f64::from(aspect.y),
    ];
    for (name, size) in names.iter().zip(sizes) {
        scope.set(*name, size);
    }
}

impl FrameScript {
    fn new(preset: &Preset) -> Self {
        let mut scope = Scope::default();
        Self {
            common: Common::new(&mut scope),
            names: Number::script_names()
                .map(|name| (!name.is_empty()).then(|| scope.name(name)))
                .collect(),
            size: scope.names(SIZE),
            init: scope.read(&preset.init),
            script: scope.read(&preset.per_frame),
            given: [0.0; Common::GIVEN],
            scope,
        }
    }

    fn prepare(&mut self, base: &Numbers, moment: &Moment, frame: &Frame, aspect: Aspect) {
        self.common.set_moment(&mut self.scope, moment);
        self.common.set_given(&mut self.scope, &self.given);
        set_size(&mut self.scope, &self.size, frame, aspect);
        for (name, number) in self.names.iter().zip(base.0) {
            if let Some(name) = name {
                self.scope.set(*name, f64::from(number));
            }
        }
    }

    /// What the script made of the numbers.
    fn results(&self, base: &Numbers) -> Numbers {
        let mut numbers = base.clone();
        for (name, number) in self.names.iter().zip(&mut numbers.0) {
            if let Some(name) = name {
                *number = self.scope.get(*name) as f32;
            }
        }
        numbers
    }
}

/// The script that runs for every point of the warp grid.
#[derive(Debug)]
struct VertexScript {
    scope: Scope,
    common: Common,
    motion: [Name; MOTION.len()],
    size: [Name; 6],
    /// `x`, `y`, `rad` and `ang`.
    place: [Name; 4],
    script: Script,
}

impl VertexScript {
    fn new(preset: &Preset) -> Self {
        let mut scope = Scope::default();
        let names: Vec<&str> = Number::script_names().collect();
        Self {
            common: Common::new(&mut scope),
            motion: MOTION.map(|number| scope.name(names[number as usize])),
            size: scope.names(SIZE),
            place: scope.names(["x", "y", "rad", "ang"]),
            script: scope.read(&preset.per_vertex),
            scope,
        }
    }

    fn motion(
        &mut self,
        point: &Point,
        aspect: Aspect,
        base: &[f32; MOTION.len()],
        shared: &mut Shared,
    ) -> Motion {
        let scope = &mut self.scope;
        let place = [
            point.at[0] * 0.5 * aspect.x + 0.5,
            point.at[1] * -0.5 * aspect.y + 0.5,
            point.radius,
            point.angle,
        ];
        for (name, value) in self.place.iter().zip(place) {
            scope.set(*name, f64::from(value));
        }
        for (name, value) in self.motion.iter().zip(base) {
            scope.set(*name, f64::from(*value));
        }
        scope.run(&self.script, shared);
        motion(self.motion.map(|name| scope.get(name) as f32))
    }
}

fn motion(numbers: [f32; MOTION.len()]) -> Motion {
    let [zoom, zoom_exponent, rotation, warp, x, y, dx, dy, sx, sy] = numbers;
    Motion {
        zoom,
        zoom_exponent,
        rotation,
        warp,
        centre: [x, y],
        push: [dx, dy],
        stretch: [sx, sy],
    }
}

/// How a picture is shown without a composite shader.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Finish {
    /// How bright the picture and its echo are.
    pub(crate) light: [f32; 2],
    /// How large the echo is seen, below 0 in a mirror.
    pub(crate) echo: [f32; 2],
    /// Which of brighten, darken, solarize and invert are on: 1, or 0.
    pub(crate) filters: [f32; 4],
}

impl Finish {
    fn of(numbers: &Numbers) -> Self {
        let gamma = numbers.get(Number::Gamma);
        let echo = numbers.get(Number::EchoAlpha);
        let has_echo = echo > 0.001;
        // With an echo, both are drawn at least once.
        let light = if has_echo {
            [(1.0 - echo) * gamma.max(1.0), echo * gamma.max(1.0)]
        } else {
            [gamma, 0.0]
        };
        let orientation = numbers.get(Number::EchoOrientation) as i32 % 4;
        let size = 1.0 / numbers.get(Number::EchoZoom);
        let mirror = |is: bool| if is { -size } else { size };
        let filters = [
            Number::Brighten,
            Number::Darken,
            Number::Solarize,
            Number::Invert,
        ];
        Self {
            light,
            echo: [mirror(orientation % 2 != 0), mirror(orientation >= 2)],
            filters: filters.map(|filter| f32::from(u8::from(numbers.is_on(filter)))),
        }
    }
}

/// The turning of one `rot_` matrix.
#[derive(Debug, Clone, Copy)]
struct Spin {
    start: [f32; 3],
    speed: [f32; 3],
    away: [f32; 3],
}

impl Spin {
    fn new(number: usize, random: &mut Random) -> Self {
        // The later ones turn faster.
        let speed = 0.9 * (number as f32 / 8.0).powf(3.2);
        Self {
            start: random.parts().map(|part: f32| part * TAU),
            speed: random.parts().map(|part: f32| (part * 2.0 - 1.0) * speed),
            away: random.parts().map(|part: f32| part * 2.0 - 1.0),
        }
    }

    fn matrix(&self, seconds: f32) -> Matrix {
        let angles = std::array::from_fn(|n| self.start[n] + self.speed[n] * seconds);
        matrix(angles, self.away)
    }
}

/// The three columns of a matrix with four rows, as shaders have it.
pub(crate) type Matrix = [[f32; 4]; 3];

/// Turns around x, moves away, and turns around z and y.
fn matrix(angles: [f32; 3], away: [f32; 3]) -> Matrix {
    let [(sx, cx), (sy, cy), (sz, cz)] = angles.map(f32::sin_cos);
    let rows = [[1.0, 0.0, 0.0], [0.0, cx, sx], [0.0, -sx, cx], away];
    let turned = rows.map(|[x, y, z]| {
        let (x, y) = (x * cz - y * sz, x * sz + y * cz);
        [x * cy + z * sy, y, z * cy - x * sy]
    });
    std::array::from_fn(|column| turned.map(|row| row[column]))
}

/// A preset at work.
#[derive(Debug)]
pub(crate) struct Scene {
    base: Numbers,
    shared: Shared,
    frame: FrameScript,
    vertex: VertexScript,
    waves: Vec<ScriptedWave>,
    shapes: Vec<ScriptedShape>,
    /// What is read, but not set up yet: scripts want to know the time and size at once.
    pending: Option<Preset>,
    random: Random,
    spins: [Spin; 20],
    random_preset: [f32; 4],
    random_frame: [f32; 4],
    /// Where in time the colours of the corners start.
    hues: [f32; 3],
    started: f64,
    seconds: f64,
    moment: Moment,
    aspect: Aspect,
    points: Vec<Point>,
    line: Vec<Vertex>,
    /// What the listener changes about it.
    pub(crate) adjust: Adjust,
    /// The numbers of the preset for this picture.
    pub(crate) numbers: Numbers,
    q: [f64; Common::GIVEN],
    /// For each point of the warp grid, which place of the last picture is seen there.
    pub(crate) sources: Vec<[f32; 2]>,
    /// What is drawn on the last picture before it is warped.
    pub(crate) under: Sketch,
    /// What is drawn on the new picture.
    pub(crate) over: Sketch,
}

impl Scene {
    pub(crate) fn new(preset: Preset, seed: u64) -> Self {
        let mut random = Random::new(seed);
        let mut shared = Shared::default();
        shared.whole_random = true;
        shared.seed(random.next());
        Self {
            base: preset.numbers.clone(),
            adjust: Adjust::default(),
            numbers: preset.numbers.clone(),
            shared,
            frame: FrameScript::new(&preset),
            vertex: VertexScript::new(&preset),
            waves: Vec::new(),
            shapes: Vec::new(),
            spins: std::array::from_fn(|n| Spin::new(n, &mut random)),
            random_preset: random.parts(),
            random_frame: [0.0; 4],
            hues: random.parts().map(|part: f32| part * 648.41),
            random,
            started: 0.0,
            seconds: 0.0,
            moment: Moment::default(),
            aspect: Aspect { x: 0.0, y: 0.0 },
            points: Vec::new(),
            line: Vec::new(),
            q: [0.0; Common::GIVEN],
            sources: Vec::new(),
            under: Sketch::default(),
            over: Sketch::default(),
            pending: Some(preset),
        }
    }

    /// Whether there was no picture of it yet.
    pub(crate) fn is_new(&self) -> bool {
        self.pending.is_some()
    }

    pub(crate) fn needs_spectrum(&self) -> bool {
        self.is_new() || self.waves.iter().any(ScriptedWave::needs_spectrum)
    }

    /// Works out the next picture.
    pub(crate) fn advance(&mut self, frame: &Frame, heard: &mut Listener) {
        let is_first = self.is_new();
        if is_first {
            self.started = frame.seconds;
        }
        self.resize(frame);
        self.seconds = frame.seconds;
        self.moment = self.moment(frame, heard);
        self.shared.time = frame.seconds;
        self.random_frame = self.random.parts();
        if let Some(preset) = self.pending.take() {
            self.set_up(preset, frame);
        }
        self.run_frame_script(frame);
        heard.smoothen(
            self.numbers.get(Number::WaveScale),
            self.numbers.get(Number::WaveSmoothing),
        );
        self.under.clear();
        if !is_first {
            // They show how the last picture moved.
            let width = frame.width as f32;
            shapes::draw_vectors(&self.numbers, &self.sources, width, &mut self.under);
        }
        self.warp();
        self.draw_over(frame, heard);
    }

    fn resize(&mut self, frame: &Frame) {
        let [width, height] = frame.size();
        let aspect = Aspect::of(width, height);
        if self.aspect != aspect {
            self.aspect = aspect;
            self.points = mesh::warp_points(aspect);
        }
    }

    fn moment(&self, frame: &Frame, heard: &Listener) -> Moment {
        let [bass, middle, treble] = heard.relative.map(f64::from);
        let [slow_bass, slow_middle, slow_treble] = heard.attenuated.map(f64::from);
        Moment([
            frame.seconds,
            f64::from(frame.fps),
            frame.count as f64,
            self.progress(),
            bass,
            middle,
            treble,
            slow_bass,
            slow_middle,
            slow_treble,
        ])
    }

    /// How much of its time the preset has been shown for.
    fn progress(&self) -> f64 {
        ((self.seconds - self.started) / SHOWN_SECONDS).min(1.0)
    }

    /// Runs the scripts that run only once.
    fn set_up(&mut self, preset: Preset, frame: &Frame) {
        let script = &mut self.frame;
        if !script.init.is_empty() {
            script.prepare(&self.base, &self.moment, frame, self.aspect);
            script.scope.run(&script.init, &mut self.shared);
            script.given = script.common.given(&script.scope);
        }
        let (moment, given, shared) = (&self.moment, &self.frame.given, &mut self.shared);
        for mut wave in preset.waves {
            wave.scaling *= self.base.get(Number::WaveScale);
            let wave = ScriptedWave::new(wave, moment, given, shared);
            self.waves.push(wave);
        }
        for shape in preset.shapes {
            let shape = ScriptedShape::new(shape, moment, given, shared);
            self.shapes.push(shape);
        }
    }

    fn run_frame_script(&mut self, frame: &Frame) {
        let script = &mut self.frame;
        script.prepare(&self.base, &self.moment, frame, self.aspect);
        script.scope.run(&script.script, &mut self.shared);
        self.numbers = script.results(&self.base);
        self.q = script.common.given(&script.scope);
        let gamma = &mut self.numbers.0[Number::Gamma as usize];
        *gamma = within(*gamma, 0.0, 8.0);
        let zoom = &mut self.numbers.0[Number::EchoZoom as usize];
        *zoom = within(*zoom, 0.001, 1000.0);
        if !self.vertex.script.is_empty() {
            let vertex = &mut self.vertex;
            vertex.common.set_moment(&mut vertex.scope, &self.moment);
            vertex.common.set_given(&mut vertex.scope, &self.q);
            set_size(&mut vertex.scope, &vertex.size, frame, self.aspect);
        }
    }

    fn warp(&mut self) {
        let speed = self.numbers.get(Number::WarpSpeed);
        let time = self.seconds as f32 * speed;
        let ripples = Ripples::new(time, self.numbers.get(Number::WarpScale));
        let base = MOTION.map(|number| self.numbers.get(number));
        let mut now = motion(base);
        self.sources.clear();
        for point in &self.points {
            if !self.vertex.script.is_empty() {
                now = self
                    .vertex
                    .motion(point, self.aspect, &base, &mut self.shared);
            }
            let moved = self.adjust.motion(now);
            self.sources
                .push(moved.source(point, self.aspect, &ripples));
        }
    }

    fn draw_over(&mut self, frame: &Frame, heard: &Listener) {
        let (aspect, size) = (self.aspect, frame.size());
        let place = Place {
            heard,
            time: self.seconds as f32,
            aspect,
            size,
        };
        let (moment, q, shared) = (&self.moment, &self.q, &mut self.shared);
        let (line, over) = (&mut self.line, &mut self.over);
        over.clear();
        for shape in &mut self.shapes {
            shape.draw(moment, q, shared, aspect, size, over);
        }
        for wave in &mut self.waves {
            wave.draw(moment, q, shared, &place, line, over);
        }
        waves::draw_mode(&self.numbers, &place, line, over);
        shapes::darken_centre(&self.numbers, aspect, over);
        shapes::draw_borders(&self.numbers, over);
    }

    /// How much of the last picture is left where there is no warp shader.
    pub(crate) fn decay(&self) -> f32 {
        let decay = f64::from(self.numbers.get(Number::Decay));
        f32::from(byte(decay)) / 255.0
    }

    pub(crate) fn finish(&self) -> Finish {
        Finish::of(&self.numbers)
    }

    pub(crate) fn blur_range(&self) -> Range {
        Range::of(&self.numbers)
    }

    /// Slowly changing light colours for the corners of the picture.
    fn hues(&self) -> [[f32; 4]; 4] {
        let time = self.seconds as f32 * 30.0;
        let [red, green, blue] = self.hues;
        std::array::from_fn(|corner| {
            let n = corner as f32;
            let parts = [
                0.6 + 0.3 * (time * 0.0143 + 3.0 + n * 21.0 + red).sin(),
                0.6 + 0.3 * (time * 0.0107 + 1.0 + n * 13.0 + green).sin(),
                0.6 + 0.3 * (time * 0.0129 + 6.0 + n * 9.0 + blue).sin(),
            ];
            let brightest = parts.iter().copied().fold(0.0, f32::max);
            let [r, g, b] = parts.map(|part| 0.5 + 0.5 * part / brightest);
            [r, g, b, 1.0]
        })
    }

    /// The colours of the corners: top right, top left, bottom right and bottom left.
    pub(crate) fn corners(&self, has_shader: bool) -> [[f32; 4]; 4] {
        let hues = self.hues();
        if has_shader {
            return hues;
        }
        let part = self.numbers.get(Number::HueShader);
        let part = if part > 0.001 { part } else { 0.0 };
        [hues[3], hues[2], hues[1], hues[0]].map(|hue| hue.map(|colour| colour * part + 1.0 - part))
    }

    /// Four of the numbers that shaders get. `size` is that of the picture.
    pub(crate) fn constant(&self, number: usize, frame: &Frame, heard: &Listener) -> [f32; 4] {
        let [width, height] = frame.size();
        let time = self.seconds as f32;
        let wave = |speeds: [f32; 4], starts: [f32; 4], wave: fn(f32) -> f32| {
            std::array::from_fn(|n| 0.5 + 0.5 * wave(time * speeds[n] + starts[n]))
        };
        let roam = |sine| wave([0.329, 1.293, 5.070, 20.051], [1.2, 3.9, 2.5, 5.4], sine);
        let slow = |sine| wave([0.0050, 0.0085, 0.0133, 0.0217], [2.7, 5.3, 4.5, 3.8], sine);
        // `vol` is a third of the treble alone, as in `MilkDrop`.
        let loudness = |[bass, middle, treble]: [f32; 3]| [bass, middle, treble, treble * 0.3333];
        match number {
            0 => {
                let aspect = self.aspect;
                [aspect.x, aspect.y, 1.0 / aspect.x, 1.0 / aspect.y]
            }
            2 => [
                ((self.seconds - self.started) % 10_000.0) as f32,
                frame.fps,
                frame.count as f32,
                self.progress() as f32,
            ],
            3 => loudness(heard.relative),
            4 => loudness(heard.attenuated),
            5 => {
                let Range { least, most } = self.blur_range();
                [most[0] - least[0], least[0], most[1] - least[1], least[1]]
            }
            6 => {
                let Range { least, most } = self.blur_range();
                [most[2] - least[2], least[2], least[0], most[0]]
            }
            7 => [width, height, 1.0 / width, 1.0 / height],
            8 => roam(f32::cos),
            9 => roam(f32::sin),
            10 => slow(f32::cos),
            11 => slow(f32::sin),
            12 => [width.log2(), width.log2(), width.log2(), 0.0],
            13 => {
                let Range { least, most } = self.blur_range();
                [least[1], most[1], least[2], most[2]]
            }
            _ => [0.0; 4],
        }
    }

    /// Writes what a shader is to know by a name into its registers.
    pub(crate) fn fill(
        &mut self,
        uniform: Uniform,
        frame: &Frame,
        heard: &Listener,
        blur_sizes: &[[u32; 2]],
        registers: &mut [[f32; 4]],
    ) {
        use crate::shader::Source;
        let sized = |[width, height]: [f32; 2]| [width, height, 1.0 / width, 1.0 / height];
        let value = match uniform {
            Uniform::RandomFrame => self.random_frame,
            Uniform::RandomPreset => self.random_preset,
            Uniform::Constant(number) => self.constant(number, frame, heard),
            Uniform::Q(bank) => std::array::from_fn(|n| self.q[bank * 4 + n] as f32),
            Uniform::Fixed(size) => sized([size, size]),
            Uniform::Size(Source::Blur(level)) => {
                let size = blur_sizes.get(level * 2 + 1).copied().unwrap_or([1, 1]);
                sized(size.map(|side| side as f32))
            }
            Uniform::Size(_) => sized(frame.size()),
            Uniform::Rotation(rotation) => {
                let matrix = match self.spins.get(rotation) {
                    Some(spin) => spin.matrix(self.seconds as f32),
                    // The last four are new for every picture.
                    None => matrix(
                        self.random.parts().map(|part: f32| part * TAU),
                        self.random.parts(),
                    ),
                };
                for (register, column) in registers.iter_mut().zip(matrix) {
                    *register = column;
                }
                return;
            }
        };
        if let Some(register) = registers.first_mut() {
            *register = value;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rise_eel::Sound;

    fn frame(count: u64) -> Frame {
        Frame {
            count,
            seconds: count as f64 / 60.0,
            fps: 60.0,
            width: 960,
            height: 540,
        }
    }

    fn run(text: &str, count: u64) -> Scene {
        let mut scene = Scene::new(Preset::read(text), 1);
        let mut listener = Listener::new();
        for count in 0..count {
            listener.hear(&Sound::default(), count, 60.0, scene.needs_spectrum());
            scene.advance(&frame(count), &mut listener);
        }
        scene
    }

    #[test]
    fn numbers_go_from_script_to_script() {
        let scene = run(
            "per_frame_init_1=q1=2; mine=3;\nper_frame_1=q2=q1*2; q1=9; decay=mine/10;\n\
             per_pixel_1=dx=q2/100; dy=q3;",
            3,
        );
        assert_eq!(scene.q[..3], [9.0, 4.0, 0.0]);
        assert_eq!(scene.numbers.get(Number::Decay), 0.3);
        let without_warp = run("warp=0\nper_pixel_1=dx=0.04;", 1);
        assert!((without_warp.sources[0][0] + 0.04).abs() < 1e-5);
    }

    #[test]
    fn each_picture_starts_from_the_preset() {
        let scene = run("fDecay=0.5\nper_frame_1=decay=decay+0.1; n=n+1; q1=n;", 5);
        assert!((scene.numbers.get(Number::Decay) - 0.6).abs() < 1e-6);
        assert_eq!(scene.q[0], 5.0);
    }

    #[test]
    fn echo_and_gamma_say_how_bright_it_is() {
        let finish = |text| Finish::of(&Preset::read(text).numbers);
        assert_eq!(finish("fGammaAdj=1.5").light, [1.5, 0.0]);
        let echo = finish("fGammaAdj=0.5\nfVideoEchoAlpha=0.25\nnVideoEchoOrientation=1");
        assert_eq!(echo.light, [0.75, 0.25]);
        assert_eq!(echo.echo, [-0.5, 0.5]);
    }

    #[test]
    fn a_matrix_turns_and_moves() {
        let still = matrix([0.0; 3], [1.0, 2.0, 3.0]);
        assert_eq!(still[0], [1.0, 0.0, 0.0, 1.0]);
        assert_eq!(still[2], [0.0, 0.0, 1.0, 3.0]);
        let quarter = std::f32::consts::FRAC_PI_2;
        // Around z, x becomes y.
        let turned = matrix([0.0, 0.0, quarter], [0.0; 3]);
        assert!((turned[1][0] - 1.0).abs() < 1e-6 && turned[0][0].abs() < 1e-6);
        // Around y, z becomes x.
        let turned = matrix([0.0, quarter, 0.0], [0.0; 3]);
        assert!((turned[0][2] - 1.0).abs() < 1e-6);
    }

    #[test]
    fn rand_is_whole() {
        let scene = run("per_frame_1=q1=rand(5); q2=q1-int(q1);", 4);
        assert_eq!(scene.q[1], 0.0);
        assert!(scene.q[0] < 5.0);
    }

    #[test]
    fn broken_numbers_do_no_harm() {
        let scene = run(
            "zoom=0\nsx=0\nfWarpScale=0\nnWaveMode=-7\nfGammaAdj=99\nnMotionVectorsX=1e30\n\
             mv_a=1\nper_frame_1=echo_zoom=0; ob_size=1/0; wave_x=log(0-1);\n\
             wavecode_0_enabled=1\nwavecode_0_samples=-5\nwavecode_0_sep=9999\n\
             wavecode_1_enabled=1\nwavecode_1_sep=-9999\nwavecode_1_smoothing=-3\n\
             shapecode_0_enabled=1\nshapecode_0_sides=-1\nshapecode_0_tex_zoom=0",
            3,
        );
        assert_eq!(scene.numbers.get(Number::Gamma), 8.0);
        assert!(scene.numbers.get(Number::EchoZoom) > 0.0);
    }
}
