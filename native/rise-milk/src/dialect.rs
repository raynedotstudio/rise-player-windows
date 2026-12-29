//! Shaders in presets are written for the compiler and graphics cards of Direct3D 9. This changes
//! what would come out differently now.

/// What the shader's own part of the text becomes. See `include.hlsl` for the rest.
pub(crate) fn modern(text: &str) -> String {
    with_safe_divisions(&without_empty_starts(text))
}

/// The compiler knows no other letters than those of ASCII, but comments have them.
pub(crate) fn without_comments(text: &str) -> String {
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
    kept.replace(|c: char| !c.is_ascii(), " ")
}

/// Leaves out `float3 name = name;`. Old compilers took the second for another one outside, and new
/// ones do not take it at all.
fn without_empty_starts(text: &str) -> String {
    let mut kept = String::with_capacity(text.len());
    for statement in text.split_inclusive(';') {
        let empty = statement.split_once('=').and_then(|(before, after)| {
            let name = after.trim_end_matches(';').trim();
            let before = before.trim_end().strip_suffix(name)?.trim_end();
            let kind = before.rfind(|c: char| !c.is_ascii_alphanumeric());
            let kind = kind.map_or(0, |at| at + 1);
            before[kind..].starts_with("float").then_some(kind)
        });
        kept.push_str(empty.map_or(statement, |kind| &statement[..kind]));
    }
    kept
}

/// Turns `a / b` into `a * _over(b)`. Nothing divided by nothing was nothing on the cards of that
/// time. Now it is no number, and all that is worked out from it is black.
fn with_safe_divisions(text: &str) -> String {
    let bytes = text.as_bytes();
    let ends = ends(bytes);
    let whole = whole_numbers(text);
    // How many brackets to close before each place.
    let mut closed = vec![0_u32; bytes.len() + 1];
    let mut safe = String::with_capacity(text.len() * 5 / 4);
    let mut skip_to = 0;
    for (at, c) in text.char_indices() {
        for _ in 0..closed[at] {
            safe.push(')');
        }
        if at < skip_to {
            continue;
        }
        let is_assigned = c == '/' && bytes.get(at + 1) == Some(&b'=');
        let start = at + 1 + usize::from(is_assigned);
        let end = match c {
            '/' if is_assigned => rest_of_statement(bytes, start, &ends),
            '/' => divisor(bytes, start, &ends),
            _ => None,
        };
        match end {
            // Whole numbers are rounded when they are divided.
            Some(end) if !words(&text[start..end]).any(|word| whole.contains(&word)) => {
                closed[end] += 1;
                safe.push_str(if is_assigned { "*=_over(" } else { "*_over(" });
                skip_to = start;
            }
            _ => safe.push(c),
        }
    }
    for _ in 0..closed[bytes.len()] {
        safe.push(')');
    }
    safe
}

fn words(text: &str) -> impl Iterator<Item = &str> {
    text.split(|c: char| !is_word(c as u32 as u8) || !c.is_ascii())
        .filter(|word| !word.is_empty())
}

fn is_word(byte: u8) -> bool {
    byte.is_ascii_alphanumeric() || byte == b'_'
}

/// The names of what is declared as a whole number, and those it starts from.
fn whole_numbers(text: &str) -> Vec<&str> {
    let mut whole = Vec::new();
    for statement in text.split([';', '{', '}', '(', ')']) {
        let mut words = words(statement);
        if words.any(|word| word.starts_with("int") || word.starts_with("uint")) {
            whole.extend(words);
        }
    }
    whole
}

/// For each opening bracket, the place after the one that closes it.
fn ends(bytes: &[u8]) -> Vec<Option<usize>> {
    let mut ends = vec![None; bytes.len()];
    let mut open = Vec::new();
    for (at, byte) in bytes.iter().enumerate() {
        match byte {
            b'(' | b'[' => open.push(at),
            b')' | b']' => {
                if let Some(start) = open.pop() {
                    ends[start] = Some(at + 1);
                }
            }
            _ => {}
        }
    }
    ends
}

/// Where what follows `/=` ends. None if there is nothing in it that could be 0.
fn rest_of_statement(bytes: &[u8], start: usize, ends: &[Option<usize>]) -> Option<usize> {
    const LONGEST: usize = 1000;
    let mut at = start;
    let mut has_name = false;
    while at < start + LONGEST {
        match bytes.get(at)? {
            b';' | b',' | b')' => return has_name.then_some(at),
            b'(' | b'[' => {
                at = ends[at]?;
                has_name = true;
            }
            byte => {
                has_name |= byte.is_ascii_alphabetic();
                at += 1;
            }
        }
    }
    None
}

/// Where the value that starts at `at` ends. None if it needs no care, or cannot be read.
fn divisor(bytes: &[u8], mut at: usize, ends: &[Option<usize>]) -> Option<usize> {
    let skip = |mut at: usize, is: fn(u8) -> bool| {
        while bytes.get(at).is_some_and(|byte| is(*byte)) {
            at += 1;
        }
        at
    };
    let is_space = |byte: u8| byte.is_ascii_whitespace();
    at = skip(at, |byte| {
        byte.is_ascii_whitespace() || byte == b'-' || byte == b'+'
    });
    match bytes.get(at)? {
        b'(' => at = ends[at]?,
        // Numbers are not 0.
        first if is_word(*first) && !first.is_ascii_digit() => at = skip(at, is_word),
        _ => return None,
    }
    loop {
        let next = skip(at, is_space);
        at = match bytes.get(next) {
            Some(b'(' | b'[') => ends[next]?,
            Some(b'.') => skip(next + 1, is_word),
            // What came before was the kind of number to make of this.
            Some(byte) if is_word(*byte) && bytes[at - 1] == b')' => return None,
            _ => return Some(at),
        };
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn comments_are_left_out() {
        assert_eq!(without_comments("a/b // c\n/* d */e/*"), "a/b \n e ");
        assert_eq!(without_comments("// M\u{f6}bius"), "");
    }

    #[test]
    fn what_starts_as_itself_does_not_start() {
        let kept = without_empty_starts("{ a = 1; } float3 a = a; float b = a; a = a; }");
        assert_eq!(kept, "{ a = 1; }  float b = a; a = a; }");
    }

    #[test]
    fn divisions_are_safe() {
        for (text, safe) in [
            ("a/b*c", "a*_over(b)*c"),
            ("a / b.xy + c", "a *_over( b.xy) + c"),
            ("1/(a/(b+c))", "1*_over((a*_over((b+c))))"),
            ("a/-length(b/c).x;", "a*_over(-length(b*_over(c)).x);"),
            ("a/b[1]/c", "a*_over(b[1])*_over(c)"),
            ("a /= b + c/d;", "a *=_over( b + c*_over(d));"),
            // These cannot go wrong, or not be read.
            ("a/2.0", "a/2.0"),
            ("a/.5", "a/.5"),
            ("a /= 2", "a /= 2"),
            ("a /= 2.0;", "a /= 2.0;"),
            ("a/(b", "a/(b"),
            ("a/(float)b", "a/(float)b"),
            ("a/", "a/"),
            ("int n = 3; a/n; a/m", "int n = 3; a/n; a*_over(m)"),
        ] {
            assert_eq!(with_safe_divisions(text), safe);
        }
    }
}
