//! The language of `MilkDrop` and AVS presets (NS-EEL): expressions over named numbers, with loops
//! and a large array. A preset runs it for every point it draws, so it is read once, into steps that
//! know where each number is.

mod parse;

use std::collections::HashMap;

const NEAR_ZERO: f64 = 0.000_01;
const BLOCK: usize = 65_536;
const BLOCKS: usize = 128;
/// How often a loop goes round at most.
const MOST_TURNS: usize = 1_048_576;
/// How many steps one run takes at most, so that no preset can hang what draws it.
const MOST_STEPS: u64 = 40_000_000;

/// What a preset is drawn from: the sound of the last moment, left and right.
#[derive(Debug, Clone)]
pub struct Sound {
    /// The newest samples, from -1 to 1.
    pub waveform: [[f32; Self::SAMPLES]; 2],
    /// How loud each frequency is from the lowest up to half the sample rate, from 0 to 1.
    pub spectrum: [[f32; Self::SAMPLES]; 2],
}

impl Sound {
    /// What Winamp gave its visualisers.
    pub const SAMPLES: usize = 576;
}

impl Default for Sound {
    fn default() -> Self {
        Self {
            waveform: [[0.0; Self::SAMPLES]; 2],
            spectrum: [[0.0; Self::SAMPLES]; 2],
        }
    }
}

/// Where a named number is.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Name(u32);

/// A large array of numbers, of which only the parts that are used take memory.
#[derive(Debug, Default)]
pub struct Memory(Vec<Option<Box<[f64]>>>);

impl Memory {
    pub fn get(&self, at: usize) -> f64 {
        let block = self.0.get(at / BLOCK).and_then(Option::as_ref);
        block.map_or(0.0, |block| block[at % BLOCK])
    }

    pub fn set(&mut self, at: usize, value: f64) {
        let block = at / BLOCK;
        if block >= BLOCKS {
            return;
        }
        if self.0.len() <= block {
            self.0.resize_with(block + 1, || None);
        }
        let block = self.0[block].get_or_insert_with(|| vec![0.0; BLOCK].into_boxed_slice());
        block[at % BLOCK] = value;
    }
}

/// What all scripts of a preset have in common.
#[derive(Debug)]
pub struct Shared {
    /// `reg00` to `reg99`.
    pub registers: [f64; 100],
    /// `gmegabuf`.
    pub memory: Memory,
    /// The last samples of the left and right channel, from -1 to 1. For `getosc`.
    pub waveform: [Vec<f32>; 2],
    /// How loud each frequency is, from 0 to 1. For `getspec`.
    pub spectrum: [Vec<f32>; 2],
    /// Seconds since the preset began. For `gettime`.
    pub time: f64,
    /// Whether `rand` gives whole numbers only, as it does in AVS.
    pub whole_random: bool,
    seed: u64,
}

impl Default for Shared {
    fn default() -> Self {
        Self {
            registers: [0.0; 100],
            memory: Memory::default(),
            waveform: [Vec::new(), Vec::new()],
            spectrum: [Vec::new(), Vec::new()],
            time: 0.0,
            whole_random: false,
            seed: 0x9E37_79B9_7F4A_7C15,
        }
    }
}

impl Shared {
    pub fn seed(&mut self, seed: u64) {
        self.seed = seed | 1;
    }

    /// From 0 up to 1.
    pub fn random(&mut self) -> f64 {
        self.seed ^= self.seed << 13;
        self.seed ^= self.seed >> 7;
        self.seed ^= self.seed << 17;
        (self.seed >> 11) as f64 / (1_u64 << 53) as f64
    }

    /// The mean of `samples` around `band`, both from 0 to 1. Channel 0 is both, 1 left, 2 right.
    fn heard(samples: &[Vec<f32>; 2], band: f64, width: f64, channel: f64) -> f64 {
        let of = |samples: &[f32]| {
            if samples.is_empty() {
                return 0.0;
            }
            let count = samples.len() as f64;
            let half = (width * count).max(1.0) / 2.0;
            let middle = band * count;
            let first = (middle - half).max(0.0) as usize;
            let end = ((middle + half).ceil().max(0.0) as usize).min(samples.len());
            if first >= end {
                return 0.0;
            }
            let sum: f64 = samples[first..end].iter().map(|s| f64::from(*s)).sum();
            sum / (end - first) as f64
        };
        match whole(channel) {
            1 => of(&samples[0]),
            2 => of(&samples[1]),
            _ => (of(&samples[0]) + of(&samples[1])) / 2.0,
        }
    }
}

/// The numbers of a script by name, in any case. One nobody has set is 0.
#[derive(Debug, Default)]
pub struct Scope {
    places: HashMap<String, u32>,
    values: Vec<f64>,
    /// `megabuf`.
    pub memory: Memory,
}

impl Scope {
    pub fn name(&mut self, name: &str) -> Name {
        let next = self.values.len() as u32;
        let name = name.to_ascii_lowercase();
        let place = *self.places.entry(name).or_insert(next);
        if place == next {
            self.values.push(0.0);
        }
        Name(place)
    }

    pub fn names<const N: usize>(&mut self, names: [&str; N]) -> [Name; N] {
        names.map(|name| self.name(name))
    }

    /// The names that start with `stem` and end in a number: `q1` to `q32`.
    pub fn numbered(&mut self, stem: &str, numbers: std::ops::Range<usize>) -> Vec<Name> {
        numbers.map(|n| self.name(&format!("{stem}{n}"))).collect()
    }

    #[inline]
    pub fn get(&self, name: Name) -> f64 {
        self.values[name.0 as usize]
    }

    #[inline]
    pub fn set(&mut self, name: Name, value: f64) {
        self.values[name.0 as usize] = value;
    }

    /// Reads a script. What cannot be read of it is left out.
    pub fn read(&mut self, text: &str) -> Script {
        parse::read(text, self)
    }

    /// Runs a script, and gives what its last expression came to.
    pub fn run(&mut self, script: &Script, shared: &mut Shared) -> f64 {
        let mut run = Run {
            scope: self,
            shared,
            steps: 0,
        };
        let mut last = 0.0;
        for step in &script.0 {
            last = run.value(step);
        }
        last
    }
}

/// A script that has been read.
#[derive(Debug, Clone, Default)]
pub struct Script(Vec<Step>);

impl Script {
    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Unary {
    Minus,
    Not,
    Sin,
    Cos,
    Tan,
    Asin,
    Acos,
    Atan,
    Sqr,
    Sqrt,
    InvSqrt,
    Exp,
    Log,
    Log10,
    Abs,
    Sign,
    Floor,
    Ceil,
    Int,
    Rand,
    GetTime,
    /// Nothing that a script asks of the mouse or of memory it frees: 0.
    Nothing,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Binary {
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    Or,
    And,
    Power,
    Equal,
    NotEqual,
    Below,
    Above,
    AtMost,
    AtLeast,
    Atan2,
    Min,
    Max,
    Sigmoid,
    BothTrue,
    EitherTrue,
}

#[derive(Debug, Clone, PartialEq)]
enum Place {
    Named(u32),
    Register(u8),
    Memory(Box<Step>),
    SharedMemory(Box<Step>),
}

#[derive(Debug, Clone, PartialEq)]
enum Step {
    Number(f64),
    Read(Place),
    Set(Place, Box<Step>),
    Change(Place, Binary, Box<Step>),
    Unary(Unary, Box<Step>),
    Binary(Binary, Box<Step>, Box<Step>),
    If(Box<Step>, Box<Step>, Box<Step>),
    AndThen(Box<Step>, Box<Step>),
    OrElse(Box<Step>, Box<Step>),
    Loop(Box<Step>, Box<Step>),
    While(Box<Step>),
    Block(Box<[Step]>),
    Heard {
        is_spectrum: bool,
        band: Box<Step>,
        width: Box<Step>,
        channel: Box<Step>,
    },
    Copy(Box<[Step; 3]>),
    Fill(Box<[Step; 3]>),
}

fn truth(is: bool) -> f64 {
    f64::from(u8::from(is))
}

fn is_true(value: f64) -> bool {
    value.abs() > NEAR_ZERO
}

/// Rust gives the nearest whole number there is, and 0 for what is no number.
fn whole(value: f64) -> i64 {
    value as i64
}

fn index(value: f64) -> usize {
    whole(value + 0.000_1).max(0) as usize
}

fn finite(value: f64) -> f64 {
    if value.is_finite() {
        value
    } else {
        0.0
    }
}

fn apply(operator: Binary, a: f64, b: f64) -> f64 {
    match operator {
        Binary::Add => a + b,
        Binary::Subtract => a - b,
        Binary::Multiply => a * b,
        Binary::Divide => {
            if b == 0.0 {
                0.0
            } else {
                a / b
            }
        }
        Binary::Modulo => match (whole(a), whole(b)) {
            (_, 0) => 0.0,
            (a, b) => (a.unsigned_abs() % b.unsigned_abs()) as f64,
        },
        Binary::Or => (whole(a) | whole(b)) as f64,
        Binary::And => (whole(a) & whole(b)) as f64,
        Binary::Power => finite(a.powf(b)),
        Binary::Equal => truth((a - b).abs() < NEAR_ZERO),
        Binary::NotEqual => truth((a - b).abs() >= NEAR_ZERO),
        Binary::Below => truth(a < b),
        Binary::Above => truth(a > b),
        Binary::AtMost => truth(a <= b),
        Binary::AtLeast => truth(a >= b),
        Binary::Atan2 => a.atan2(b),
        Binary::Min => a.min(b),
        Binary::Max => a.max(b),
        Binary::Sigmoid => {
            let t = 1.0 + (-a * b).exp();
            if t.abs() > NEAR_ZERO {
                1.0 / t
            } else {
                0.0
            }
        }
        Binary::BothTrue => truth(is_true(a) && is_true(b)),
        Binary::EitherTrue => truth(is_true(a) || is_true(b)),
    }
}

struct Run<'a> {
    scope: &'a mut Scope,
    shared: &'a mut Shared,
    steps: u64,
}

enum Spot {
    Named(u32),
    Register(u8),
    Memory(usize),
    SharedMemory(usize),
}

impl Run<'_> {
    fn spot(&mut self, place: &Place) -> Spot {
        match place {
            Place::Named(at) => Spot::Named(*at),
            Place::Register(at) => Spot::Register(*at),
            Place::Memory(at) => Spot::Memory(index(self.value(at))),
            Place::SharedMemory(at) => Spot::SharedMemory(index(self.value(at))),
        }
    }

    fn get(&self, spot: &Spot) -> f64 {
        match spot {
            Spot::Named(at) => self.scope.values[*at as usize],
            Spot::Register(at) => self.shared.registers[usize::from(*at)],
            Spot::Memory(at) => self.scope.memory.get(*at),
            Spot::SharedMemory(at) => self.shared.memory.get(*at),
        }
    }

    fn set(&mut self, spot: &Spot, value: f64) {
        match spot {
            Spot::Named(at) => self.scope.values[*at as usize] = value,
            Spot::Register(at) => self.shared.registers[usize::from(*at)] = value,
            Spot::Memory(at) => self.scope.memory.set(*at, value),
            Spot::SharedMemory(at) => self.shared.memory.set(*at, value),
        }
    }

    fn unary(&mut self, function: Unary, a: f64) -> f64 {
        match function {
            Unary::Minus => -a,
            Unary::Not => truth(!is_true(a)),
            Unary::Sin => a.sin(),
            Unary::Cos => a.cos(),
            Unary::Tan => a.tan(),
            Unary::Asin => finite(a.asin()),
            Unary::Acos => finite(a.acos()),
            Unary::Atan => a.atan(),
            Unary::Sqr => a * a,
            Unary::Sqrt => a.abs().sqrt(),
            Unary::InvSqrt => finite(1.0 / a.abs().sqrt()),
            Unary::Exp => finite(a.exp()),
            Unary::Log => finite(a.ln()),
            Unary::Log10 => finite(a.log10()),
            Unary::Abs => a.abs(),
            Unary::Sign => truth(a > 0.0) - truth(a < 0.0),
            Unary::Floor => a.floor(),
            Unary::Ceil => a.ceil(),
            Unary::Int => a.trunc(),
            Unary::Rand => {
                let random = self.shared.random() * a.max(1.0);
                if self.shared.whole_random {
                    random.floor()
                } else {
                    random
                }
            }
            Unary::GetTime => self.shared.time - if a < 0.0 { 0.0 } else { a },
            Unary::Nothing => 0.0,
        }
    }

    fn value(&mut self, step: &Step) -> f64 {
        self.steps += 1;
        match step {
            Step::Number(number) => *number,
            Step::Read(Place::Named(at)) => self.scope.values[*at as usize],
            Step::Read(place) => {
                let spot = self.spot(place);
                self.get(&spot)
            }
            Step::Set(place, value) => {
                let spot = self.spot(place);
                let value = self.value(value);
                self.set(&spot, value);
                value
            }
            Step::Change(place, operator, value) => {
                let spot = self.spot(place);
                let value = self.value(value);
                let value = apply(*operator, self.get(&spot), value);
                self.set(&spot, value);
                value
            }
            Step::Unary(function, a) => {
                let a = self.value(a);
                self.unary(*function, a)
            }
            Step::Binary(operator, a, b) => {
                let a = self.value(a);
                let b = self.value(b);
                apply(*operator, a, b)
            }
            Step::If(is, then, otherwise) => {
                if is_true(self.value(is)) {
                    self.value(then)
                } else {
                    self.value(otherwise)
                }
            }
            Step::AndThen(a, b) => truth(is_true(self.value(a)) && is_true(self.value(b))),
            Step::OrElse(a, b) => truth(is_true(self.value(a)) || is_true(self.value(b))),
            Step::Loop(turns, step) => {
                let turns = (whole(self.value(turns)).max(0) as usize).min(MOST_TURNS);
                let mut last = 0.0;
                for _ in 0..turns {
                    if self.steps > MOST_STEPS {
                        break;
                    }
                    last = self.value(step);
                }
                last
            }
            Step::While(step) => {
                let mut last = 0.0;
                for _ in 0..MOST_TURNS {
                    last = self.value(step);
                    if !is_true(last) || self.steps > MOST_STEPS {
                        break;
                    }
                }
                last
            }
            Step::Block(steps) => {
                let mut last = 0.0;
                for step in steps {
                    last = self.value(step);
                }
                last
            }
            Step::Heard {
                is_spectrum,
                band,
                width,
                channel,
            } => {
                let (band, width) = (self.value(band), self.value(width));
                let channel = self.value(channel);
                let samples = if *is_spectrum {
                    &self.shared.spectrum
                } else {
                    &self.shared.waveform
                };
                Shared::heard(samples, band, width, channel)
            }
            Step::Copy(parts) => {
                let [to, from, count] = [0, 1, 2].map(|n| self.value(&parts[n]));
                let (at, from, count) = (index(to), index(from), index(count).min(BLOCK * 4));
                let copied: Vec<f64> = (0..count)
                    .map(|n| self.scope.memory.get(from + n))
                    .collect();
                for (n, value) in copied.into_iter().enumerate() {
                    self.scope.memory.set(at + n, value);
                }
                to
            }
            Step::Fill(parts) => {
                let [to, value, count] = [0, 1, 2].map(|n| self.value(&parts[n]));
                for n in 0..index(count).min(BLOCK * 4) {
                    self.scope.memory.set(index(to) + n, value);
                }
                to
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run(text: &str) -> f64 {
        let mut scope = Scope::default();
        let script = scope.read(text);
        scope.run(&script, &mut Shared::default())
    }

    #[test]
    fn sums_follow_the_usual_order() {
        assert_eq!(run("1+2*3"), 7.0);
        assert_eq!(run("-2*-(3-1)"), 4.0);
        assert_eq!(run("2^3^1*2"), 16.0);
        assert_eq!(run("7%4|8"), 11.0);
        assert_eq!(run("1/0"), 0.0);
        assert_eq!(run("1.5e2 + .5"), 150.5);
        assert_eq!(run("$xFF + $PI*0"), 255.0);
        assert_eq!(run("1 < 2 && !(3 == 4)"), 1.0);
        assert_eq!(run("0 ? 5 : 6"), 6.0);
    }

    #[test]
    fn numbers_are_kept_by_name() {
        assert_eq!(run("A = 2; b = a + 1; b *= a; b"), 6.0);
        assert_eq!(run("reg07 = 4; reg07 + REG07"), 8.0);
        assert_eq!(run("megabuf(5) = 3; x = 5; x[0] + 0[5]"), 6.0);
        assert_eq!(run("gmegabuf(70000) = 3; gmem[70000]"), 3.0);
        assert_eq!(run("assign(c, 5); c"), 5.0);
        assert_eq!(run("if(above(2,1), d = 7, d = 8); d"), 7.0);
    }

    #[test]
    fn loops_end() {
        assert_eq!(run("n = 0; loop(10, n = n + 1; m = n * 2); m"), 20.0);
        assert_eq!(run("n = 5; while(n = n - 1; n); n"), 0.0);
        assert_eq!(run("n = 5; while(exec2(n = n - 1, n)); n"), 0.0);
        assert_eq!(run("while(1); 3"), 3.0);
        assert_eq!(run("memset(10, 4, 3); memcpy(20, 10, 3); megabuf(22)"), 4.0);
    }

    #[test]
    fn what_cannot_be_read_is_left_out() {
        assert_eq!(run("a = 1; // a = 2;\n b = /* 5 */ 3;\n a + b"), 4.0);
        assert_eq!(run("a = 1; b = ) 3; a = a + 1; a"), 2.0);
        assert_eq!(run("a = nothing(3); 5"), 5.0);
        assert_eq!(run(""), 0.0);
        assert_eq!(run(";;; 4 ;;"), 4.0);
        assert_eq!(run(&"(".repeat(100_000)), 0.0);
    }

    #[test]
    fn the_sound_can_be_asked_for() {
        let mut scope = Scope::default();
        let script = scope.read("getosc(0.5, 0.1, 1) + getspec(0, 0, 0)");
        let mut shared = Shared {
            waveform: [vec![0.5; 576], vec![0.0; 576]],
            spectrum: [vec![0.25; 576], vec![0.25; 576]],
            ..Shared::default()
        };
        assert!((scope.run(&script, &mut shared) - 0.75).abs() < 1e-9);
    }
}
