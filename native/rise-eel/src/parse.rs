//! Reads the text of a script.

use super::{Binary, Place, Scope, Script, Step, Unary};

/// Real presets go a few deep. Reading is recursive, so there is a limit.
const DEEPEST: usize = 120;

#[derive(Debug, Clone, PartialEq)]
enum Token {
    Number(f64),
    Name(String),
    Sign(&'static str),
}

const SIGNS: [&str; 36] = [
    "===", "!==", "<<=", ">>=", "==", "!=", "<=", ">=", "&&", "||", "+=", "-=", "*=", "/=", "%=",
    "|=", "&=", "^=", "<<", ">>", "+", "-", "*", "/", "%", "|", "&", "^", "<", ">", "=", "!", "?",
    ":", ",", ";",
];
const BRACKETS: [&str; 4] = ["(", ")", "[", "]"];

pub(super) fn read(text: &str, scope: &mut Scope) -> Script {
    let tokens = tokens(text);
    let mut reader = Reader {
        tokens: &tokens,
        at: 0,
        depth: 0,
        scope,
    };
    if let Some(steps) = reader.steps() {
        if reader.at == tokens.len() {
            return Script(steps);
        }
    }
    // One mistake does not cost the rest of the script.
    let mut steps = Vec::new();
    for statement in statements(&tokens) {
        let mut reader = Reader {
            tokens: statement,
            at: 0,
            depth: 0,
            scope,
        };
        if let Some(step) = reader.step() {
            if reader.at == statement.len() {
                steps.push(step);
            }
        }
    }
    Script(steps)
}

/// The parts between the semicolons that are not in brackets.
fn statements(tokens: &[Token]) -> Vec<&[Token]> {
    let mut depth = 0_i32;
    let mut parts = Vec::new();
    let mut first = 0;
    for (at, token) in tokens.iter().enumerate() {
        match token {
            Token::Sign("(" | "[") => depth += 1,
            Token::Sign(")" | "]") => depth = (depth - 1).max(0),
            Token::Sign(";") if depth == 0 => {
                parts.push(&tokens[first..at]);
                first = at + 1;
            }
            _ => {}
        }
    }
    parts.push(&tokens[first..]);
    parts.retain(|part| !part.is_empty());
    parts
}

fn tokens(text: &str) -> Vec<Token> {
    let mut found = Vec::new();
    let mut rest = text;
    'next: while let Some(first) = rest.chars().next() {
        if first.is_whitespace() || first == '\0' {
            rest = &rest[first.len_utf8()..];
        } else if rest.starts_with("//") {
            rest = rest.find('\n').map_or("", |end| &rest[end..]);
        } else if rest.starts_with("/*") {
            rest = rest.find("*/").map_or("", |end| &rest[end + 2..]);
        } else if first.is_ascii_digit() || first == '.' {
            let (number, length) = number(rest);
            found.push(Token::Number(number));
            rest = &rest[length..];
        } else if first == '$' {
            let (number, length) = constant(rest);
            found.push(Token::Number(number));
            rest = &rest[length..];
        } else if first.is_ascii_alphabetic() || first == '_' {
            let is_part = |c: char| c.is_ascii_alphanumeric() || c == '_';
            let end = rest.find(|c| !is_part(c)).unwrap_or(rest.len());
            found.push(Token::Name(rest[..end].to_ascii_lowercase()));
            rest = &rest[end..];
        } else {
            for sign in SIGNS.iter().chain(&BRACKETS) {
                if rest.starts_with(sign) {
                    found.push(Token::Sign(sign));
                    rest = &rest[sign.len()..];
                    continue 'next;
                }
            }
            // No part of the language. What it is in does not make sense, and is left out.
            found.push(Token::Sign("unknown"));
            rest = &rest[first.len_utf8()..];
        }
    }
    found
}

fn number(text: &str) -> (f64, usize) {
    let bytes = text.as_bytes();
    let digits = |from: usize| {
        let count = bytes[from..].iter().take_while(|b| b.is_ascii_digit());
        from + count.count()
    };
    let mut end = digits(0);
    if bytes.get(end) == Some(&b'.') {
        end = digits(end + 1);
    }
    if matches!(bytes.get(end), Some(b'e' | b'E')) {
        let sign = usize::from(matches!(bytes.get(end + 1), Some(b'+' | b'-')));
        if bytes.get(end + 1 + sign).is_some_and(u8::is_ascii_digit) {
            end = digits(end + 1 + sign);
        }
    }
    (text[..end].parse().unwrap_or(0.0), end)
}

/// A number that starts with a dollar sign: `$PI`, `$xFF` or `$'A'`.
fn constant(text: &str) -> (f64, usize) {
    let starts = |start: &str| {
        text.get(..start.len())
            .is_some_and(|text| text.eq_ignore_ascii_case(start))
    };
    if starts("$pi") {
        (std::f64::consts::PI, 3)
    } else if starts("$phi") {
        (1.618_033_988_749_895, 4)
    } else if starts("$e") {
        (std::f64::consts::E, 2)
    } else if starts("$x") {
        let digits = text[2..].bytes().take_while(u8::is_ascii_hexdigit).count();
        let number = u64::from_str_radix(&text[2..2 + digits], 16);
        (number.unwrap_or(0) as f64, 2 + digits)
    } else if text.as_bytes().get(1) == Some(&b'\'') && text.as_bytes().get(3) == Some(&b'\'') {
        (f64::from(text.as_bytes()[2]), 4)
    } else {
        (0.0, 1)
    }
}

struct Reader<'a> {
    tokens: &'a [Token],
    at: usize,
    depth: usize,
    scope: &'a mut Scope,
}

impl Reader<'_> {
    fn is_next(&self, sign: &str) -> bool {
        matches!(self.tokens.get(self.at), Some(Token::Sign(next)) if *next == sign)
    }

    fn take(&mut self, sign: &str) -> bool {
        let is_next = self.is_next(sign);
        self.at += usize::from(is_next);
        is_next
    }

    fn sign(&self) -> Option<&'static str> {
        match self.tokens.get(self.at) {
            Some(Token::Sign(sign)) => Some(sign),
            _ => None,
        }
    }

    /// Steps with semicolons between them, up to a bracket, a comma or the end.
    fn steps(&mut self) -> Option<Vec<Step>> {
        let mut steps = Vec::new();
        loop {
            while self.take(";") {}
            if self.at == self.tokens.len() || matches!(self.sign(), Some(")" | "," | "]")) {
                return Some(steps);
            }
            steps.push(self.step()?);
            if self.at < self.tokens.len() && !matches!(self.sign(), Some(")" | "," | "]" | ";")) {
                return None;
            }
        }
    }

    fn block(&mut self) -> Option<Step> {
        let mut steps = self.steps()?;
        Some(match steps.len() {
            0 => Step::Number(0.0),
            1 => steps.remove(0),
            _ => Step::Block(steps.into_boxed_slice()),
        })
    }

    fn step(&mut self) -> Option<Step> {
        if self.depth >= DEEPEST {
            return None;
        }
        self.depth += 1;
        let step = self.assignment();
        self.depth -= 1;
        step
    }

    fn assignment(&mut self) -> Option<Step> {
        let left = self.choice()?;
        let operator = match self.sign() {
            Some("=") => None,
            Some("+=") => Some(Binary::Add),
            Some("-=") => Some(Binary::Subtract),
            Some("*=") => Some(Binary::Multiply),
            Some("/=") => Some(Binary::Divide),
            Some("%=") => Some(Binary::Modulo),
            Some("|=") => Some(Binary::Or),
            Some("&=") => Some(Binary::And),
            Some("^=") => Some(Binary::Power),
            _ => return Some(left),
        };
        self.at += 1;
        let value = Box::new(self.step()?);
        assign(left, operator, value)
    }

    fn choice(&mut self) -> Option<Step> {
        let is = self.binary(0)?;
        if !self.take("?") {
            return Some(is);
        }
        let then = self.step()?;
        let otherwise = if self.take(":") {
            self.step()?
        } else {
            Step::Number(0.0)
        };
        Some(Step::If(Box::new(is), Box::new(then), Box::new(otherwise)))
    }

    fn binary(&mut self, level: usize) -> Option<Step> {
        const LEVELS: usize = 7;
        if level == LEVELS {
            return self.unary();
        }
        let mut left = self.binary(level + 1)?;
        while let Some(sign) = self.sign() {
            let operator = match (level, sign) {
                (0, "||" | "&&") => {
                    self.at += 1;
                    let (a, b) = (Box::new(left), Box::new(self.binary(level + 1)?));
                    left = if sign == "&&" {
                        Step::AndThen(a, b)
                    } else {
                        Step::OrElse(a, b)
                    };
                    continue;
                }
                (1, "==" | "===") => Binary::Equal,
                (1, "!=" | "!==") => Binary::NotEqual,
                (1, "<") => Binary::Below,
                (1, ">") => Binary::Above,
                (1, "<=") => Binary::AtMost,
                (1, ">=") => Binary::AtLeast,
                (2, "|") => Binary::Or,
                (3, "&") => Binary::And,
                (4, "+") => Binary::Add,
                (4, "-") => Binary::Subtract,
                (5, "*") => Binary::Multiply,
                (5, "/") => Binary::Divide,
                (5, "%") => Binary::Modulo,
                (6, "^") => Binary::Power,
                _ => break,
            };
            self.at += 1;
            let right = self.binary(level + 1)?;
            left = two(operator, left, right);
        }
        Some(left)
    }

    fn unary(&mut self) -> Option<Step> {
        if self.depth >= DEEPEST {
            return None;
        }
        self.depth += 1;
        let step = self.signed();
        self.depth -= 1;
        step
    }

    fn signed(&mut self) -> Option<Step> {
        if self.take("-") {
            return Some(match self.unary()? {
                Step::Number(number) => Step::Number(-number),
                step => Step::Unary(Unary::Minus, Box::new(step)),
            });
        }
        if self.take("+") {
            return self.unary();
        }
        if self.take("!") {
            return Some(Step::Unary(Unary::Not, Box::new(self.unary()?)));
        }
        let mut step = self.single()?;
        // `a[b]` is the number at `a + b` of the array.
        while self.take("[") {
            let at = self.block()?;
            if !self.take("]") {
                return None;
            }
            let is_shared = matches!(&step, Step::Read(Place::Named(name)) if self.is_gmem(*name));
            step = if is_shared {
                Step::Read(Place::SharedMemory(Box::new(at)))
            } else {
                Step::Read(Place::Memory(Box::new(two(Binary::Add, step, at))))
            };
        }
        Some(step)
    }

    fn is_gmem(&self, name: u32) -> bool {
        self.scope.places.get("gmem") == Some(&name)
    }

    fn single(&mut self) -> Option<Step> {
        let token = self.tokens.get(self.at)?.clone();
        self.at += 1;
        match token {
            Token::Number(number) => Some(Step::Number(number)),
            Token::Sign("(") => {
                let step = self.block()?;
                self.take(")").then_some(step)
            }
            Token::Sign(_) => None,
            Token::Name(name) => {
                if self.take("(") {
                    let mut given = vec![self.block()?];
                    while self.take(",") {
                        given.push(self.block()?);
                    }
                    return if self.take(")") {
                        call(&name, given)
                    } else {
                        None
                    };
                }
                Some(Step::Read(self.place(&name)))
            }
        }
    }

    fn place(&mut self, name: &str) -> Place {
        let register = name.strip_prefix("reg").filter(|n| n.len() == 2);
        match register.and_then(|n| n.parse().ok()) {
            Some(register) => Place::Register(register),
            None => Place::Named(self.scope.name(name).0),
        }
    }
}

fn assign(to: Step, operator: Option<Binary>, value: Box<Step>) -> Option<Step> {
    let place = match to {
        Step::Read(place) => place,
        // Which of two is set can be chosen.
        Step::If(is, then, otherwise) => {
            let then = assign(*then, operator, value.clone())?;
            let otherwise = assign(*otherwise, operator, value)?;
            return Some(Step::If(is, Box::new(then), Box::new(otherwise)));
        }
        _ => return None,
    };
    Some(match operator {
        Some(operator) => Step::Change(place, operator, value),
        None => Step::Set(place, value),
    })
}

fn two(operator: Binary, a: Step, b: Step) -> Step {
    match (&a, &b) {
        (Step::Number(a), Step::Number(b)) => Step::Number(super::apply(operator, *a, *b)),
        _ => Step::Binary(operator, Box::new(a), Box::new(b)),
    }
}

fn call(name: &str, given: Vec<Step>) -> Option<Step> {
    let unary = match name {
        "sin" => Unary::Sin,
        "cos" => Unary::Cos,
        "tan" => Unary::Tan,
        "asin" => Unary::Asin,
        "acos" => Unary::Acos,
        "atan" => Unary::Atan,
        "sqr" => Unary::Sqr,
        "sqrt" => Unary::Sqrt,
        "invsqrt" => Unary::InvSqrt,
        "exp" => Unary::Exp,
        "log" => Unary::Log,
        "log10" => Unary::Log10,
        "abs" => Unary::Abs,
        "sign" => Unary::Sign,
        "floor" => Unary::Floor,
        "ceil" => Unary::Ceil,
        "int" => Unary::Int,
        "bnot" => Unary::Not,
        "rand" => Unary::Rand,
        "gettime" => Unary::GetTime,
        "getkbmouse" | "freembuf" | "setmousepos" => Unary::Nothing,
        _ => return call_many(name, given),
    };
    let first = given.into_iter().next()?;
    Some(Step::Unary(unary, Box::new(first)))
}

fn call_many(name: &str, mut given: Vec<Step>) -> Option<Step> {
    let binary = match name {
        "atan2" => Binary::Atan2,
        "pow" => Binary::Power,
        "min" => Binary::Min,
        "max" => Binary::Max,
        "sigmoid" => Binary::Sigmoid,
        "equal" => Binary::Equal,
        "below" => Binary::Below,
        "above" => Binary::Above,
        "band" => Binary::BothTrue,
        "bor" => Binary::EitherTrue,
        _ => {
            let mut next = || {
                if given.is_empty() {
                    Step::Number(0.0)
                } else {
                    given.remove(0)
                }
            };
            return Some(match name {
                "if" => Step::If(Box::new(next()), Box::new(next()), Box::new(next())),
                "loop" => Step::Loop(Box::new(next()), Box::new(next())),
                "while" => Step::While(Box::new(next())),
                "assign" => return assign(next(), None, Box::new(next())),
                "megabuf" => Step::Read(Place::Memory(Box::new(next()))),
                "gmegabuf" => Step::Read(Place::SharedMemory(Box::new(next()))),
                "exec2" => Step::Block(Box::new([next(), next()])),
                "exec3" => Step::Block(Box::new([next(), next(), next()])),
                "memcpy" => Step::Copy(Box::new([next(), next(), next()])),
                "memset" => Step::Fill(Box::new([next(), next(), next()])),
                "getosc" | "getspec" => Step::Heard {
                    is_spectrum: name == "getspec",
                    band: Box::new(next()),
                    width: Box::new(next()),
                    channel: Box::new(next()),
                },
                _ => return None,
            });
        }
    };
    if given.len() < 2 {
        return None;
    }
    let b = given.swap_remove(1);
    let a = given.swap_remove(0);
    Some(Step::Binary(binary, Box::new(a), Box::new(b)))
}
