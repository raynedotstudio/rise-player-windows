//! The small language of `MilkDrop` and AVS presets: `name = expression` over named numbers. Presets
//! run it for every point they draw, so it is read once, into steps that know where each number is.

use std::collections::HashMap;

use super::random::Random;

/// Real presets go a few deep. Reading is recursive, so there is a limit.
const DEEPEST: usize = 100;
const NEAR_ZERO: f64 = 1e-9;

/// The place of a number in a [`Scope`].
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) struct Name(usize);

/// Numbers by name, in any case. One nobody has set is 0.
#[derive(Debug, Default)]
pub(super) struct Scope {
    places: HashMap<String, usize>,
    values: Vec<f64>,
    random: Random,
}

impl Scope {
    pub fn name(&mut self, name: &str) -> Name {
        let next = self.values.len();
        let place = *self.places.entry(name.to_lowercase()).or_insert(next);
        if place == next {
            self.values.push(0.0);
        }
        Name(place)
    }

    pub fn names<const N: usize>(&mut self, names: [&str; N]) -> [Name; N] {
        names.map(|name| self.name(name))
    }

    pub fn get(&self, name: Name) -> f64 {
        self.values[name.0]
    }

    pub fn set(&mut self, name: Name, value: f64) {
        self.values[name.0] = value;
    }

    pub fn set_all<const N: usize>(&mut self, names: [Name; N], values: [f64; N]) {
        for (name, value) in names.into_iter().zip(values) {
            self.set(name, value);
        }
    }

    pub fn get_all<const N: usize>(&self, names: [Name; N]) -> [f64; N] {
        names.map(|name| self.get(name))
    }
}

#[derive(Debug, Clone, Copy)]
enum Function {
    Sin,
    Cos,
    Tan,
    Asin,
    Acos,
    Atan,
    Atan2,
    Abs,
    Sqrt,
    Sqr,
    Int,
    Log,
    Exp,
    Pow,
    Min,
    Max,
    Below,
    Above,
    Equal,
    Not,
    And,
    Or,
    If,
    Sigmoid,
    Rand,
    /// One that is not known gives back what it is given.
    Same,
}

impl Function {
    fn of(name: &str) -> Self {
        match name.to_lowercase().as_str() {
            "sin" => Self::Sin,
            "cos" => Self::Cos,
            "tan" => Self::Tan,
            "asin" => Self::Asin,
            "acos" => Self::Acos,
            "atan" => Self::Atan,
            "atan2" => Self::Atan2,
            "abs" => Self::Abs,
            "sqrt" => Self::Sqrt,
            "sqr" => Self::Sqr,
            "int" => Self::Int,
            "log" => Self::Log,
            "exp" => Self::Exp,
            "pow" => Self::Pow,
            "min" => Self::Min,
            "max" => Self::Max,
            "below" => Self::Below,
            "above" => Self::Above,
            "equal" => Self::Equal,
            "bnot" => Self::Not,
            "band" => Self::And,
            "bor" => Self::Or,
            "if" => Self::If,
            "sigmoid" => Self::Sigmoid,
            "rand" => Self::Rand,
            _ => Self::Same,
        }
    }

    fn of_numbers(self, [a, b, c]: [f64; 3], random: &mut Random) -> f64 {
        let is_set = |v: f64| v.abs() > NEAR_ZERO;
        let truth = |is: bool| f64::from(u8::from(is));
        match self {
            Self::Sin => a.sin(),
            Self::Cos => a.cos(),
            Self::Tan => a.tan(),
            Self::Asin => a.clamp(-1.0, 1.0).asin(),
            Self::Acos => a.clamp(-1.0, 1.0).acos(),
            Self::Atan => a.atan(),
            Self::Atan2 => a.atan2(b),
            Self::Abs => a.abs(),
            Self::Sqrt => a.max(0.0).sqrt(),
            Self::Sqr => a * a,
            Self::Int => a.floor(),
            Self::Log => a.max(NEAR_ZERO).ln(),
            Self::Exp => a.clamp(-20.0, 20.0).exp(),
            Self::Pow => a.powf(b),
            Self::Min => a.min(b),
            Self::Max => a.max(b),
            Self::Below => truth(a < b),
            Self::Above => truth(a > b),
            Self::Equal => truth((a - b).abs() < 1e-6),
            Self::Not => truth(!is_set(a)),
            Self::And => truth(is_set(a) && is_set(b)),
            Self::Or => truth(is_set(a) || is_set(b)),
            Self::If if is_set(a) => b,
            Self::If => c,
            Self::Sigmoid => 1.0 / (1.0 + (-a * b.max(0.01)).exp()),
            Self::Rand => random.unit() * a.max(1.0),
            Self::Same => a,
        }
    }
}

/// A step. Each takes the numbers it needs from the end of a list, and leaves its own there.
#[derive(Debug, Clone, Copy)]
enum Step {
    Number(f64),
    Read(Name),
    Negate,
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    Power,
    /// With how many numbers it is given.
    Call(Function, usize),
    Assign(Name),
}

/// Statements that are ready to run.
#[derive(Debug, Default)]
pub(super) struct Script(Vec<Step>);

impl Script {
    /// Reads the statements in some lines. What is not an assignment is passed over.
    pub fn read<'a>(lines: impl IntoIterator<Item = &'a str>, scope: &mut Scope) -> Self {
        let mut steps = Vec::new();
        for line in lines {
            let line = line.split("//").next().unwrap_or_default();
            for statement in line.split(';') {
                let Some((name, value)) = statement.trim().split_once('=') else {
                    continue;
                };
                if name.is_empty() {
                    continue;
                }
                let mut reader = Reader {
                    text: value.trim(),
                    scope,
                    steps: &mut steps,
                    depth: 0,
                };
                reader.sum();
                steps.push(Step::Assign(scope.name(name.trim())));
            }
        }
        Self(steps)
    }

    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    pub fn run(&self, scope: &mut Scope) {
        let mut stack = Vec::with_capacity(16);
        for step in &self.0 {
            // The reader leaves every step what it needs.
            let mut take = || stack.pop().unwrap_or(0.0);
            let result = match *step {
                Step::Number(number) => number,
                Step::Read(name) => scope.get(name),
                Step::Negate => -take(),
                Step::Call(function, count) => {
                    let mut given = [0.0; 3];
                    for place in (0..count).rev() {
                        let number = take();
                        if let Some(given) = given.get_mut(place) {
                            *given = number;
                        }
                    }
                    function.of_numbers(given, &mut scope.random)
                }
                Step::Assign(name) => {
                    let value = take();
                    if value.is_finite() {
                        scope.set(name, value);
                    }
                    continue;
                }
                Step::Add
                | Step::Subtract
                | Step::Multiply
                | Step::Divide
                | Step::Remainder
                | Step::Power => {
                    let (right, left) = (take(), take());
                    match step {
                        Step::Add => left + right,
                        Step::Subtract => left - right,
                        Step::Multiply => left * right,
                        Step::Power => left.powf(right),
                        _ if right.abs() <= NEAR_ZERO || right.is_nan() => 0.0,
                        Step::Divide => left / right,
                        _ => left % right,
                    }
                }
            };
            stack.push(result);
        }
    }
}

struct Reader<'a> {
    /// What is still to be read.
    text: &'a str,
    scope: &'a mut Scope,
    steps: &'a mut Vec<Step>,
    depth: usize,
}

impl<'a> Reader<'a> {
    fn next(&mut self) -> Option<char> {
        self.text = self.text.trim_start();
        self.text.chars().next()
    }

    fn skip(&mut self, c: char) {
        self.text = &self.text[c.len_utf8()..];
    }

    fn take_if(&mut self, wanted: char) -> bool {
        let is_next = self.next() == Some(wanted);
        if is_next {
            self.skip(wanted);
        }
        is_next
    }

    fn take_while(&mut self, is_part: impl Fn(char) -> bool) -> &'a str {
        let end = self.text.find(|c| !is_part(c)).unwrap_or(self.text.len());
        let (taken, rest) = self.text.split_at(end);
        self.text = rest;
        taken
    }

    fn sum(&mut self) {
        self.product();
        while let Some(sign @ ('+' | '-')) = self.next() {
            self.skip(sign);
            self.product();
            let is_plus = sign == '+';
            self.steps
                .push(if is_plus { Step::Add } else { Step::Subtract });
        }
    }

    fn product(&mut self) {
        self.power();
        while let Some(sign @ ('*' | '/' | '%')) = self.next() {
            self.skip(sign);
            self.power();
            self.steps.push(match sign {
                '*' => Step::Multiply,
                '/' => Step::Divide,
                _ => Step::Remainder,
            });
        }
    }

    fn power(&mut self) {
        self.signed();
        if self.take_if('^') {
            self.deeper(Self::power);
            self.steps.push(Step::Power);
        }
    }

    fn signed(&mut self) {
        let mut is_negative = false;
        while let Some(sign @ ('+' | '-')) = self.next() {
            self.skip(sign);
            is_negative ^= sign == '-';
        }
        self.value();
        if is_negative {
            self.steps.push(Step::Negate);
        }
    }

    /// Reads something inside something else. What is too deep is not read, and is 0.
    fn deeper(&mut self, read: fn(&mut Self)) {
        if self.depth == DEEPEST {
            self.text = "";
            self.steps.push(Step::Number(0.0));
            return;
        }
        self.depth += 1;
        read(self);
        self.depth -= 1;
    }

    fn value(&mut self) {
        let step = match self.next() {
            Some('(') => {
                self.skip('(');
                self.deeper(Self::sum);
                self.take_if(')');
                return;
            }
            Some(c) if c.is_ascii_digit() || c == '.' => {
                let number = self.take_while(|c| c.is_ascii_digit() || c == '.');
                Step::Number(number.parse().unwrap_or(0.0))
            }
            Some(c) if c.is_alphabetic() || c == '_' => {
                let name = self.take_while(|c| c.is_alphanumeric() || c == '_');
                if self.take_if('(') {
                    let count = self.arguments();
                    Step::Call(Function::of(name), count)
                } else {
                    Step::Read(self.scope.name(name))
                }
            }
            Some(other) => {
                self.skip(other);
                Step::Number(0.0)
            }
            None => Step::Number(0.0),
        };
        self.steps.push(step);
    }

    fn arguments(&mut self) -> usize {
        let mut count = 0;
        while !self.text.is_empty() {
            self.deeper(Self::sum);
            count += 1;
            if !self.take_if(',') {
                self.take_if(')');
                break;
            }
        }
        count
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn value(text: &str) -> f64 {
        let mut scope = Scope::default();
        let two = scope.name("Two");
        scope.set(two, 2.0);
        let script = Script::read([format!("result = {text}").as_str()], &mut scope);
        script.run(&mut scope);
        let result = scope.name("result");
        scope.get(result)
    }

    #[test]
    fn expressions_follow_the_usual_order() {
        for (text, expected) in [
            ("1 + 2 * 3", 7.0),
            ("(1 + 2) * 3", 9.0),
            ("2 ^ 3 ^ 2", 512.0),
            ("-2 ^ 2", 4.0),
            ("7 % 4 - 1", 2.0),
            ("--3", 3.0),
            ("1 / 0", 0.0),
            ("two * TWO", 4.0),
            ("missing", 0.0),
            ("if(above(two, 1), 5, 6)", 5.0),
            ("min(3, max(1, 2))", 2.0),
            ("unknown(4, 5)", 4.0),
            ("sqrt(-4)", 0.0),
            ("1.2.3", 0.0),
            ("sin(", 0.0),
            ("(((2", 2.0),
            ("", 0.0),
        ] {
            assert!((value(text) - expected).abs() < 1e-12, "{text}");
        }
        assert!((0.0..3.0).contains(&value("rand(3)")));
    }

    #[test]
    fn nonsense_is_passed_over() {
        let mut scope = Scope::default();
        let lines = [
            "a = 1; b = a + 1 // c = 9",
            "no assignment; = 4;; a = log(0) * 0 / a",
        ];
        let script = Script::read(lines, &mut scope);
        script.run(&mut scope);
        let names = scope.names(["a", "b", "c"]);
        assert_eq!(scope.get_all(names), [0.0, 2.0, 0.0]);
        let endless = Script::read(["a = 1e; a = pow(10, 400)"], &mut scope);
        endless.run(&mut scope);
        assert_eq!(scope.get(names[0]).to_bits(), 1.0_f64.to_bits());
    }

    #[test]
    fn very_deep_expressions_do_no_harm() {
        for open in ["(", "sin(", "2^", "-"] {
            assert!(value(&open.repeat(100_000)).is_finite());
        }
    }
}
