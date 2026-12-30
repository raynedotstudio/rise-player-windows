//! Takes HLSL apart into words, and carries out what is said with `#`.

use std::collections::HashMap;
use std::rc::Rc;

/// More than any shader has, for those that are damaged and grow without end.
const MOST_WORDS: usize = 400_000;

#[derive(Debug, Clone, PartialEq)]
pub(super) enum Word {
    Name(Rc<str>),
    Whole(Rc<str>),
    Real(Rc<str>),
    Sign(&'static str),
}

impl Word {
    pub(super) fn is(&self, sign: &str) -> bool {
        matches!(self, Self::Sign(is) if *is == sign)
    }

    pub(super) fn name(&self) -> Option<&str> {
        match self {
            Self::Name(name) => Some(name),
            _ => None,
        }
    }
}

/// From the longest down, so that `<<=` is not taken for `<<`.
const SIGNS: [&str; 47] = [
    "<<=", ">>=", "...", "##", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "==",
    "!=", "<=", ">=", "&&", "||", "<<", ">>", "::", "(", ")", "[", "]", "{", "}", "<", ">", "+",
    "-", "*", "/", "%", "&", "|", "^", "!", "~", "?", ":", ";", ",", ".", "=",
];

/// A name that stands for something else.
#[derive(Debug)]
struct Macro {
    /// None for one that is not called.
    takes: Option<Vec<Rc<str>>>,
    body: Vec<Word>,
}

/// A word, and the names it came from, which must not be replaced in it again.
#[derive(Debug, Clone)]
struct Traced {
    word: Word,
    from: Rc<Vec<Rc<str>>>,
}

/// All words of a shader, with nothing left to replace.
pub(super) fn read(text: &str) -> Result<Vec<Word>, String> {
    let text = without_comments(text)
        .replace("\\\r\n", " ")
        .replace("\\\n", " ");
    let mut macros = HashMap::new();
    let mut words = Vec::new();
    let mut waiting = Vec::new();
    // For each `#if` around this line: whether it is read, and whether any part of it was.
    let mut parts: Vec<(bool, bool)> = Vec::new();
    for line in text.lines() {
        let is_read = parts.iter().all(|(is_read, _)| *is_read);
        let Some(order) = line.trim_start().strip_prefix('#') else {
            if is_read {
                split(line, &mut waiting)?;
            }
            continue;
        };
        replace(&mut waiting, &macros, &mut words)?;
        let order = order.trim_start();
        let end = order.find(|c: char| !c.is_ascii_alphabetic());
        let (order, rest) = order.split_at(end.unwrap_or(order.len()));
        match order {
            "if" | "ifdef" | "ifndef" => {
                let is_met = is_read
                    && match order {
                        "if" => is_true(rest, &macros)?,
                        _ => macros.contains_key(rest.trim()) == (order == "ifdef"),
                    };
                parts.push((is_met, is_met));
            }
            "elif" | "else" => {
                let (_, was_read) = parts.pop().ok_or("There is an #else without an #if.")?;
                let is_around = parts.iter().all(|(is_read, _)| *is_read);
                let is_met = is_around && !was_read && (order == "else" || is_true(rest, &macros)?);
                parts.push((is_met, was_read || is_met));
            }
            "endif" => {
                parts.pop().ok_or("There is an #endif without an #if.")?;
            }
            "define" if is_read => define(rest, &mut macros)?,
            "undef" if is_read => {
                macros.remove(rest.trim());
            }
            "error" if is_read => return Err(rest.trim().to_owned()),
            _ => {}
        }
    }
    replace(&mut waiting, &macros, &mut words)?;
    Ok(words)
}

fn without_comments(text: &str) -> String {
    let mut kept = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find('/') {
        kept.push_str(&rest[..at]);
        rest = &rest[at..];
        if rest.starts_with("//") {
            rest = rest.find('\n').map_or("", |end| &rest[end..]);
        } else if rest.starts_with("/*") {
            rest = rest[2..].find("*/").map_or("", |end| &rest[end + 4..]);
            kept.push(' ');
        } else {
            kept.push('/');
            rest = &rest[1..];
        }
    }
    kept.push_str(rest);
    kept
}

fn split(line: &str, words: &mut Vec<Word>) -> Result<(), String> {
    let mut rest = line.trim_start();
    while let Some(first) = rest.chars().next() {
        let second = rest.as_bytes().get(1).copied().unwrap_or(0);
        if first.is_ascii_alphabetic() || first == '_' {
            let end = rest.find(|c: char| !c.is_ascii_alphanumeric() && c != '_');
            let (name, after) = rest.split_at(end.unwrap_or(rest.len()));
            words.push(Word::Name(name.into()));
            rest = after;
        } else if first.is_ascii_digit() || first == '.' && second.is_ascii_digit() {
            let (number, after) = number(rest)?;
            words.push(number);
            rest = after;
        } else {
            let sign = SIGNS.iter().find(|sign| rest.starts_with(**sign));
            let sign = sign.ok_or_else(|| format!("'{first}' was not expected."))?;
            words.push(Word::Sign(sign));
            rest = &rest[sign.len()..];
        }
        rest = rest.trim_start();
    }
    if words.len() > MOST_WORDS {
        return Err("It is too long.".into());
    }
    Ok(())
}

fn number(text: &str) -> Result<(Word, &str), String> {
    let bytes = text.as_bytes();
    let digits = |mut at: usize| {
        while bytes.get(at).is_some_and(u8::is_ascii_digit) {
            at += 1;
        }
        at
    };
    if text.starts_with("0x") || text.starts_with("0X") {
        let end = text[2..].find(|c: char| !c.is_ascii_hexdigit());
        let (number, rest) = text.split_at(end.map_or(text.len(), |end| end + 2));
        let value = u32::from_str_radix(&number[2..], 16).map_err(|error| error.to_string())?;
        let rest = rest.trim_start_matches(['u', 'U', 'l', 'L']);
        return Ok((Word::Whole((value as i32).to_string().into()), rest));
    }
    let mut end = digits(0);
    let mut is_real = false;
    // `1.xxx` is a number too, and then what is taken of it.
    let is_part = |at: usize| {
        let next = bytes.get(at + 1).copied().unwrap_or(0);
        matches!(next, b'x' | b'r') && !matches!(bytes.get(at + 2), Some(b'0'..=b'9'))
    };
    if bytes.get(end) == Some(&b'.') && !is_part(end) {
        is_real = true;
        end = digits(end + 1);
    }
    if matches!(bytes.get(end), Some(b'e' | b'E')) {
        let sign = usize::from(matches!(bytes.get(end + 1), Some(b'+' | b'-')));
        let last = digits(end + 1 + sign);
        if last > end + 1 + sign {
            is_real = true;
            end = last;
        }
    }
    let (number, mut rest) = text.split_at(end);
    let after = rest.trim_start_matches(['f', 'F', 'h', 'H']);
    if after.len() < rest.len() {
        is_real = true;
        rest = after;
    }
    rest = rest.trim_start_matches(['l', 'L', 'u', 'U']);
    if is_real {
        let mut number = number.to_owned();
        if !number.contains(['.', 'e', 'E']) {
            number.push_str(".0");
        }
        return Ok((Word::Real(number.into()), rest));
    }
    let value: Result<u32, _> = number.parse();
    Ok(match value {
        Ok(value) => (Word::Whole((value as i32).to_string().into()), rest),
        Err(_) => (Word::Real(format!("{number}.0").into()), rest),
    })
}

fn define(text: &str, macros: &mut HashMap<Rc<str>, Macro>) -> Result<(), String> {
    let text = text.trim_start();
    let end = text.find(|c: char| !c.is_ascii_alphanumeric() && c != '_');
    let (name, mut rest) = text.split_at(end.unwrap_or(text.len()));
    if name.is_empty() {
        return Err("A #define has no name.".into());
    }
    let mut takes = None;
    // Only a bracket right after the name is for what it takes.
    if let Some(after) = rest.strip_prefix('(') {
        let (names, after) = after.split_once(')').ok_or("A #define is not whole.")?;
        let names = names.split(',').map(str::trim);
        takes = Some(
            names
                .filter(|name| !name.is_empty())
                .map(Rc::from)
                .collect(),
        );
        rest = after;
    }
    let mut body = Vec::new();
    split(rest, &mut body)?;
    macros.insert(name.into(), Macro { takes, body });
    Ok(())
}

/// Moves words on, with those that stand for others replaced.
fn replace(
    waiting: &mut Vec<Word>,
    macros: &HashMap<Rc<str>, Macro>,
    words: &mut Vec<Word>,
) -> Result<(), String> {
    let nothing = Rc::new(Vec::new());
    let traced = waiting.drain(..).map(|word| Traced {
        word,
        from: Rc::clone(&nothing),
    });
    let replaced = replaced(traced.collect(), macros, 0)?;
    words.extend(replaced.into_iter().map(|traced| traced.word));
    if words.len() > MOST_WORDS {
        return Err("It is too long.".into());
    }
    Ok(())
}

fn replaced(
    mut words: Vec<Traced>,
    macros: &HashMap<Rc<str>, Macro>,
    depth: usize,
) -> Result<Vec<Traced>, String> {
    const DEEPEST: usize = 64;
    if depth > DEEPEST {
        return Err("Too much is nested.".into());
    }
    let mut done = Vec::with_capacity(words.len());
    // The next word is the last, so that others can be put before it.
    words.reverse();
    while let Some(next) = words.pop() {
        if done.len() + words.len() > MOST_WORDS {
            return Err("It is too long.".into());
        }
        let known = next.word.name().and_then(|name| macros.get_key_value(name));
        let Some((name, known)) = known.filter(|(name, _)| !next.from.contains(name)) else {
            done.push(next);
            continue;
        };
        let mut from = Vec::clone(&next.from);
        let Some(takes) = &known.takes else {
            from.push(Rc::clone(name));
            let from = Rc::new(from);
            words.extend(known.body.iter().rev().map(|word| Traced {
                word: word.clone(),
                from: Rc::clone(&from),
            }));
            continue;
        };
        if !words.last().is_some_and(|after| after.word.is("(")) {
            done.push(next);
            continue;
        }
        let (mut given, last) = given(&mut words)?;
        if takes.is_empty() && given.len() == 1 && given[0].is_empty() {
            given.clear();
        }
        if given.len() != takes.len() {
            return Err(format!("'{name}' is not given what it takes."));
        }
        let given = given
            .into_iter()
            .map(|words| replaced(words, macros, depth + 1))
            .collect::<Result<Vec<_>, _>>()?;
        from.retain(|name| last.from.contains(name));
        from.push(Rc::clone(name));
        let from = Rc::new(from);
        let mut body = Vec::new();
        for word in &known.body {
            let place = word
                .name()
                .and_then(|word| takes.iter().position(|name| &**name == word));
            match place {
                Some(place) => body.extend(given[place].iter().map(|given| {
                    let mut all = Vec::clone(&given.from);
                    all.extend(from.iter().cloned());
                    Traced {
                        word: given.word.clone(),
                        from: Rc::new(all),
                    }
                })),
                None => body.push(Traced {
                    word: word.clone(),
                    from: Rc::clone(&from),
                }),
            }
        }
        words.extend(body.into_iter().rev());
    }
    Ok(done)
}

/// What is between the brackets that come next, parted by commas, and the last bracket.
fn given(words: &mut Vec<Traced>) -> Result<(Vec<Vec<Traced>>, Traced), String> {
    let mut given = vec![Vec::new()];
    let mut depth = 0;
    while let Some(next) = words.pop() {
        if let Word::Sign(sign) = next.word {
            match sign {
                "(" => {
                    depth += 1;
                    if depth == 1 {
                        continue;
                    }
                }
                ")" => {
                    depth -= 1;
                    if depth == 0 {
                        return Ok((given, next));
                    }
                }
                "," if depth == 1 => {
                    given.push(Vec::new());
                    continue;
                }
                _ => {}
            }
        }
        if let Some(last) = given.last_mut() {
            last.push(next);
        }
    }
    Err("A bracket is not closed.".into())
}

fn is_true(text: &str, macros: &HashMap<Rc<str>, Macro>) -> Result<bool, String> {
    let mut words = Vec::new();
    split(text, &mut words)?;
    // `defined` asks about a name, not about what that stands for.
    let mut asked = Vec::with_capacity(words.len());
    let mut words = words.into_iter().peekable();
    while let Some(word) = words.next() {
        if word.name() != Some("defined") {
            asked.push(word);
            continue;
        }
        let has_brackets = words.next_if(|next| next.is("(")).is_some();
        let is_known = words
            .next()
            .is_some_and(|name| name.name().is_some_and(|name| macros.contains_key(name)));
        if has_brackets {
            words.next_if(|next| next.is(")"));
        }
        asked.push(Word::Whole(i32::from(is_known).to_string().into()));
    }
    let mut plain = Vec::new();
    replace(&mut asked, macros, &mut plain)?;
    let mut sum = Sum {
        words: &plain,
        depth: 0,
    };
    Ok(sum.both_sides(0)? != 0)
}

/// Works out what is behind an `#if`.
struct Sum<'a> {
    words: &'a [Word],
    depth: usize,
}

impl Sum<'_> {
    fn both_sides(&mut self, weakest: u8) -> Result<i64, String> {
        self.depth += 1;
        if self.depth > 200 {
            return Err("Too much is nested.".into());
        }
        let mut left = self.one()?;
        while let Some(Word::Sign(sign)) = self.words.first() {
            let strength = match *sign {
                "||" => 1,
                "&&" => 2,
                "==" | "!=" => 3,
                "<" | ">" | "<=" | ">=" => 4,
                "+" | "-" => 5,
                "*" | "/" | "%" => 6,
                _ => break,
            };
            if strength <= weakest {
                break;
            }
            self.words = &self.words[1..];
            let right = self.both_sides(strength)?;
            left = match *sign {
                "||" => i64::from(left != 0 || right != 0),
                "&&" => i64::from(left != 0 && right != 0),
                "==" => i64::from(left == right),
                "!=" => i64::from(left != right),
                "<" => i64::from(left < right),
                ">" => i64::from(left > right),
                "<=" => i64::from(left <= right),
                ">=" => i64::from(left >= right),
                "+" => left.wrapping_add(right),
                "-" => left.wrapping_sub(right),
                "*" => left.wrapping_mul(right),
                "/" => left.checked_div(right).unwrap_or(0),
                _ => left.checked_rem(right).unwrap_or(0),
            };
        }
        self.depth -= 1;
        Ok(left)
    }

    fn one(&mut self) -> Result<i64, String> {
        const WRONG: &str = "An #if does not make sense.";
        let (first, rest) = self.words.split_first().ok_or(WRONG)?;
        self.words = rest;
        match first {
            Word::Whole(number) => number.parse().map_err(|_| WRONG.into()),
            Word::Real(number) => number
                .parse::<f64>()
                .map(|n| n as i64)
                .map_err(|_| WRONG.into()),
            // What nobody has defined is nothing.
            Word::Name(_) => Ok(0),
            Word::Sign("!") => Ok(i64::from(self.one()? == 0)),
            Word::Sign("-") => Ok(self.one()?.wrapping_neg()),
            Word::Sign("(") => {
                let value = self.both_sides(0)?;
                let is_closed = self.words.first().is_some_and(|word| word.is(")"));
                self.words = self.words.get(1..).unwrap_or_default();
                is_closed.then_some(value).ok_or_else(|| WRONG.into())
            }
            Word::Sign(_) => Err(WRONG.into()),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn plain(text: &str) -> String {
        let words = read(text).expect("words");
        let words = words.iter().map(|word| match word {
            Word::Name(text) | Word::Whole(text) | Word::Real(text) => text.to_string(),
            Word::Sign(sign) => (*sign).to_owned(),
        });
        words.collect::<Vec<_>>().join(" ")
    }

    #[test]
    fn names_stand_for_others() {
        assert_eq!(
            plain("#define pow(x, y) pow(abs(x), y)\npow(pow(a, b), 2)"),
            "pow ( abs ( pow ( abs ( a ) , b ) ) , 2 )"
        );
        assert_eq!(
            plain("#define Get(uv) (tex2D(s,uv).xyz)\n#define uv _uv.xy\n#define P Get\nP(uv*2)"),
            "( tex2D ( s , _uv . xy * 2 ) . xyz )"
        );
        assert_eq!(plain("#define a a + b\n#define b a\na"), "a + a");
        assert_eq!(
            plain("#define twice(x) \\\n x*2\ntwice( (1,2)\n)"),
            "( 1 , 2 ) * 2"
        );
        assert_eq!(
            plain("#define f(x) x\nf + 1\n#undef f\nf(2)"),
            "f + 1 f ( 2 )"
        );
        assert!(read("#define f(x) x\nf(1,2)").is_err());
        assert!(read("#define f(x) x\nf(1").is_err());
    }

    #[test]
    fn only_what_is_met_is_read() {
        let text = "#define two 2\n#if two == 1\na\n#elif defined(two) && !defined three\nb\n\
                    #if 0\nc\n#else\nd\n#endif\n#else\ne\n#endif\n#ifndef two\nf\n#endif\ng";
        assert_eq!(plain(text), "b d g");
        assert!(read("#endif").is_err());
    }

    #[test]
    fn numbers_are_whole_or_not() {
        assert_eq!(
            plain("1 1. .5 1f 1e3 0x10 2.5e-3h 08 7u"),
            "1 1. .5 1.0 1e3 16 2.5e-3 8 7"
        );
        assert_eq!(plain("x.x 1.xx a/**/b // c"), "x . x 1 . xx a b");
        assert_eq!(plain("a<<=b>=c"), "a <<= b >= c");
    }

    #[test]
    fn what_never_ends_is_refused() {
        let mut bomb = String::from("#define a0 x x x x x x x x x x\n");
        for n in 1..9 {
            let last = format!("a{} ", n - 1).repeat(10);
            bomb.push_str(&format!("#define a{n} {last}\n"));
        }
        assert!(read(&(bomb + "a8")).is_err());
        assert!(read(&format!("#if {}1\n", "(".repeat(9000))).is_err());
    }
}
