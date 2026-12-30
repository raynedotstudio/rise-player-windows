//! Turns the shaders of presets into GLSL, for systems without Direct3D and its compiler.
//!
//! What is read is what [`crate::shader::assemble`] puts together, which is HLSL as it was for
//! Direct3D 9. It is written out as it is read, with every value turned into what it is used as,
//! since GLSL does not do that by itself. All names are replaced by numbers, as presets use some
//! that mean something in GLSL.

mod kinds;
mod known;
mod words;

use crate::shader::Uniform;
use kinds::{gathered, row, together, Base, Kind, Record, Shape, Term, BOOL, FLOAT, INT};
use known::put;
use std::collections::{BTreeSet, HashMap};
use std::fmt::Write;
use words::Word;

/// How deep things can be nested. Real shaders stay far below it.
const DEEPEST: usize = 220;
/// How often a loop goes around at most. The compiler of Direct3D 9 took no more than a quarter of
/// that, and the graphics card cannot be stopped by anybody.
const MOST_ROUNDS: u32 = 1024;
/// The name of the numbers that change with every picture.
pub(crate) const NUMBERS: &str = "given";

/// A shader that reads one picture for each pixel, and writes one.
#[derive(Debug, Default)]
pub(crate) struct Glsl {
    /// Without the line that says which version it is.
    pub(crate) text: String,
    /// What is known by a name, and its first register.
    pub(crate) uniforms: Vec<(Uniform, usize)>,
    /// How many registers there are.
    pub(crate) registers: usize,
    /// The pictures it reads, by their names in HLSL and in GLSL, and whether they are cubes.
    pub(crate) pictures: Vec<(String, String, bool)>,
}

/// The error says what is wrong with it.
pub(crate) fn translate(text: &str, entry: &str) -> Result<Glsl, String> {
    let words = words::read(text)?;
    let mut writer = Writer::new(&words);
    writer.whole().map_err(|problem| {
        let near = &words[writer.at.saturating_sub(4)..words.len().min(writer.at + 3)];
        let near: Vec<_> = near.iter().map(shown).collect();
        format!("{problem} (near '{}')", near.join(" "))
    })?;
    writer.finish(entry)
}

fn shown(word: &Word) -> &str {
    match word {
        Word::Name(text) | Word::Whole(text) | Word::Real(text) => text,
        Word::Sign(sign) => sign,
    }
}

type Outcome<T = ()> = Result<T, String>;

/// Something with a name that is worth something.
#[derive(Debug, Clone)]
struct Named {
    text: String,
    kind: Kind,
    value: Option<i64>,
    /// Its place among those outside of functions, if it is one.
    global: Option<usize>,
}

/// What is declared outside of functions.
#[derive(Debug)]
struct Global {
    name: String,
    text: String,
    kind: Kind,
    /// What it starts as.
    start: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Way {
    In,
    Out,
    InOut,
}

#[derive(Debug, Clone)]
struct Taken {
    kind: Kind,
    way: Way,
}

#[derive(Debug, Clone)]
struct Function {
    text: String,
    takes: Vec<Taken>,
    gives: Kind,
}

struct Writer<'a> {
    words: &'a [Word],
    at: usize,
    depth: usize,
    /// How many names were given so far.
    count: usize,
    functions: HashMap<String, Vec<Function>>,
    records: Vec<Record>,
    globals: Vec<Global>,
    used: BTreeSet<usize>,
    /// What is known by a name, from the outside to the inside.
    scopes: Vec<HashMap<String, Named>>,
    /// Records and functions.
    done: String,
    /// The function that is being written.
    body: String,
    /// What it needs to put aside.
    asides: String,
    gives: Kind,
}

impl<'a> Writer<'a> {
    fn new(words: &'a [Word]) -> Self {
        Self {
            words,
            at: 0,
            depth: 0,
            count: 0,
            functions: HashMap::new(),
            records: Vec::new(),
            globals: Vec::new(),
            used: BTreeSet::new(),
            scopes: vec![HashMap::new()],
            done: String::new(),
            body: String::new(),
            asides: String::new(),
            gives: Kind::Void,
        }
    }

    fn finish(self, entry: &str) -> Outcome<Glsl> {
        let entry = self.functions.get(entry).and_then(|all| all.last());
        let entry = entry.ok_or("There is no shader.")?;
        let mut glsl = Glsl::default();
        let (mut head, mut starts) = (String::new(), String::new());
        for &used in &self.used {
            let global = &self.globals[used];
            let (name, text) = (&global.name, &global.text);
            if let Kind::Sampler { is_cube } = global.kind {
                line(
                    &mut head,
                    format_args!("uniform {} {text};", global.kind.name()),
                );
                glsl.pictures.push((name.clone(), text.clone(), is_cube));
                continue;
            }
            line(&mut head, format_args!("{} {text};", global.kind.name()));
            let uniform = Uniform::named(name).zip(global.kind.number());
            if let Some((uniform, (base, shape))) = uniform {
                let first = glsl.registers;
                let start = Kind::Number(base, shape).name();
                line(
                    &mut starts,
                    format_args!("{text}={start}({});", registers(first, shape)),
                );
                glsl.uniforms.push((uniform, first));
                glsl.registers += match shape {
                    Shape::Matrix(_, columns) => usize::from(columns),
                    _ => 1,
                };
            } else if let Some(start) = &global.start {
                line(&mut starts, format_args!("{text}={start};"));
            } else if let Some(nothing) = global.kind.nothing(&self.records) {
                line(&mut starts, format_args!("{text}={nothing};"));
            }
        }
        if glsl.registers > 0 {
            line(
                &mut head,
                format_args!("uniform vec4 {NUMBERS}[{}];", glsl.registers),
            );
        }
        // What is no number is black, as it is in Direct3D.
        glsl.text = format!(
            "in vec4 colour;\nin vec4 uv;\nin vec2 rad_ang;\nout vec4 shown;\n{}{head}{}\
             void main(){{\n{starts}vec4 result=vec4(0);\n{}(colour,uv,rad_ang,result);\n\
             shown=mix(result,vec4(0),is_nothing(result));\n}}\n",
            known::HELPERS,
            self.done,
            entry.text,
        );
        Ok(glsl)
    }

    // --- Words ---

    fn next(&self) -> Option<&'a Word> {
        self.words.get(self.at)
    }

    fn after(&self, count: usize) -> Option<&'a Word> {
        self.words.get(self.at + count)
    }

    fn is(&self, sign: &str) -> bool {
        self.next().is_some_and(|word| word.is(sign))
    }

    fn is_word(&self, name: &str) -> bool {
        self.next().and_then(Word::name) == Some(name)
    }

    fn take(&mut self, sign: &str) -> bool {
        let is_it = self.is(sign);
        self.at += usize::from(is_it);
        is_it
    }

    fn take_word(&mut self, name: &str) -> bool {
        let is_it = self.is_word(name);
        self.at += usize::from(is_it);
        is_it
    }

    fn want(&mut self, sign: &str) -> Outcome {
        self.take(sign)
            .then_some(())
            .ok_or_else(|| format!("'{sign}' was expected."))
    }

    fn name(&mut self) -> Outcome<&'a str> {
        let name = self
            .next()
            .and_then(Word::name)
            .ok_or("A name was expected.")?;
        self.at += 1;
        Ok(name)
    }

    /// Passes over everything up to where this bracket closes.
    fn skip(&mut self, open: &str, close: &str) -> Outcome {
        self.want(open)?;
        let mut depth = 1;
        while depth > 0 {
            let word = self.next().ok_or("A bracket is not closed.")?;
            depth += i32::from(word.is(open)) - i32::from(word.is(close));
            self.at += 1;
        }
        Ok(())
    }

    /// `: TEXCOORD0` and `: register(c0)` say where a value comes from.
    fn skip_origin(&mut self) -> Outcome {
        while self.take(":") {
            self.name()?;
            if self.is("(") {
                self.skip("(", ")")?;
            }
        }
        Ok(())
    }

    fn deeper<T>(&mut self, what: impl FnOnce(&mut Self) -> Outcome<T>) -> Outcome<T> {
        self.depth += 1;
        if self.depth > DEEPEST {
            return Err("Too much is nested.".into());
        }
        let outcome = what(self);
        self.depth -= 1;
        outcome
    }

    fn new_name(&mut self, letter: char) -> String {
        self.count += 1;
        format!("{letter}{}", self.count)
    }

    fn write(&mut self, text: impl AsRef<str>) {
        self.body.push_str(text.as_ref());
    }

    // --- Kinds and names ---

    /// Passes over what is said about a value besides its kind. Whether it never changes.
    fn skip_manners(&mut self) -> bool {
        const MANNERS: [&str; 16] = [
            "static",
            "const",
            "uniform",
            "extern",
            "volatile",
            "inline",
            "precise",
            "shared",
            "nointerpolation",
            "linear",
            "centroid",
            "noperspective",
            "row_major",
            "column_major",
            "unorm",
            "snorm",
        ];
        let mut is_fixed = false;
        while let Some(name) = self.next().and_then(Word::name) {
            if !MANNERS.contains(&name) {
                break;
            }
            is_fixed |= name == "const";
            self.at += 1;
        }
        is_fixed
    }

    /// Whether a kind comes next.
    fn is_kind(&self) -> bool {
        let Some(name) = self.next().and_then(Word::name) else {
            return false;
        };
        // What was declared since has the name now.
        self.find(name).is_none()
            && (name == "unsigned"
                || Kind::named(name).is_some()
                || self.records.iter().any(|record| record.name == name))
    }

    fn kind(&mut self) -> Outcome<Kind> {
        let name = self.name()?;
        if name == "unsigned" {
            self.take_word("int");
            return Ok(Kind::Number(Base::Uint, Shape::One));
        }
        if let Some(number) = self.records.iter().rposition(|record| record.name == name) {
            return Ok(Kind::Record(number));
        }
        let kind = Kind::named(name).ok_or_else(|| format!("'{name}' is no kind of value."))?;
        if !matches!(name, "vector" | "matrix") || !self.take("<") {
            return Ok(kind);
        }
        // `vector<float, 3>` is `float3`.
        let mut whole = self.name()?.to_owned();
        while self.take(",") {
            let Some(Word::Whole(size)) = self.next() else {
                return Err("A size was expected.".into());
            };
            self.at += 1;
            if whole.ends_with(|c: char| c.is_ascii_digit()) {
                whole.push('x');
            }
            whole.push_str(size);
        }
        self.want(">")?;
        Kind::named(&whole).ok_or_else(|| format!("'{whole}' is no kind of value."))
    }

    /// What is behind a name can say that there are many of it.
    fn many(&mut self, kind: Kind) -> Outcome<Kind> {
        const LONGEST: i64 = 4096;
        let mut sizes = Vec::new();
        while self.take("[") {
            if self.take("]") {
                sizes.push(0);
                continue;
            }
            let size = self.ternary()?;
            let size = size.value.filter(|size| (1..=LONGEST).contains(size));
            sizes.push(size.ok_or("How long it is has to be known.")? as usize);
            self.want("]")?;
        }
        Ok(sizes
            .into_iter()
            .rev()
            .fold(kind, |kind, size| Kind::Array(Box::new(kind), size)))
    }

    fn find(&self, name: &str) -> Option<&Named> {
        self.scopes.iter().rev().find_map(|scope| scope.get(name))
    }

    fn declare(&mut self, name: &str, named: Named) {
        if let Some(scope) = self.scopes.last_mut() {
            scope.insert(name.to_owned(), named);
        }
    }

    // --- Outside of functions ---

    fn whole(&mut self) -> Outcome {
        while self.next().is_some() {
            if self.take(";") {
                continue;
            }
            if self.is("[") {
                self.skip("[", "]")?;
                continue;
            }
            if self.is_word("cbuffer") || self.is_word("technique") || self.is_word("typedef") {
                return Err(format!("'{}' is not known.", self.name()?));
            }
            if self.is_word("struct") {
                self.record()?;
                continue;
            }
            let is_fixed = self.skip_manners();
            let is_open = self.is_word("sampler");
            let kind = self.kind()?;
            if self.after(1).is_some_and(|word| word.is("(")) {
                self.function(kind)?;
            } else {
                self.globals(&kind, is_fixed, is_open)?;
            }
        }
        Ok(())
    }

    fn record(&mut self) -> Outcome {
        self.at += 1;
        let name = self.name()?.to_owned();
        self.want("{")?;
        let mut fields = Vec::new();
        while !self.take("}") {
            self.skip_manners();
            let kind = self.kind()?;
            loop {
                let name = self.name()?.to_owned();
                let kind = self.many(kind.clone())?;
                kind.nothing(&self.records)
                    .ok_or("This cannot be in a struct.")?;
                self.skip_origin()?;
                fields.push((name, kind));
                if !self.take(",") {
                    break;
                }
            }
            self.want(";")?;
        }
        if fields.is_empty() {
            return Err("There is nothing in a struct.".into());
        }
        let kind = Kind::Record(self.records.len());
        let mut text = format!("struct {}{{", kind.name());
        for (n, (_, kind)) in fields.iter().enumerate() {
            let _ = write!(text, "{} m{n};", kind.name());
        }
        line(&mut self.done, format_args!("{text}}};"));
        self.records.push(Record { name, fields });
        if self.is(";") {
            return Ok(());
        }
        self.globals(&kind, false, false)
    }

    /// A plain `sampler` is whatever it is read as.
    fn is_read_as_cube(&self, name: &str) -> bool {
        self.words[self.at..].windows(3).any(|words| {
            words[0].name().is_some_and(|read| read.starts_with("tex3D"))
                && words[1].is("(")
                && words[2].name() == Some(name)
        })
    }

    /// `is_open` is whether they are samplers that do not say of what.
    fn globals(&mut self, kind: &Kind, is_fixed: bool, is_open: bool) -> Outcome {
        loop {
            let name = self.name()?.to_owned();
            let kind = if is_open && self.is_read_as_cube(&name) {
                Kind::Sampler { is_cube: true }
            } else {
                kind.clone()
            };
            let mut kind = self.many(kind)?;
            self.skip_origin()?;
            if self.is("<") {
                self.skip("<", ">")?;
            }
            let (mut start, mut value) = (None, None);
            if self.take("=") {
                if self.take_word("sampler_state") || matches!(kind, Kind::Texture) {
                    self.skip("{", "}")?;
                } else {
                    let term;
                    (term, kind) = self.start(kind)?;
                    value = term.value.filter(|_| is_fixed);
                    start = Some(term.text);
                }
            } else if self.is("{") {
                self.skip("{", "}")?;
            }
            let text = self.new_name('g');
            let named = Named {
                text: text.clone(),
                kind: kind.clone(),
                value,
                global: Some(self.globals.len()),
            };
            self.globals.push(Global {
                name: name.clone(),
                text,
                kind,
                start,
            });
            self.declare(&name, named);
            if !self.take(",") {
                break;
            }
        }
        self.want(";")
    }

    fn function(&mut self, gives: Kind) -> Outcome {
        let name = self.name()?.to_owned();
        self.want("(")?;
        let (mut takes, mut names) = (Vec::new(), Vec::new());
        self.take_word("void");
        while !self.take(")") {
            if !takes.is_empty() {
                self.want(",")?;
            }
            let mut way = Way::In;
            loop {
                self.skip_manners();
                way = match self.next().and_then(Word::name) {
                    Some("in") => Way::In,
                    Some("out") => Way::Out,
                    Some("inout") => Way::InOut,
                    _ => break,
                };
                self.at += 1;
            }
            let kind = self.kind()?;
            let name = if self.next().and_then(Word::name).is_some() {
                self.name()?.to_owned()
            } else {
                String::new()
            };
            let kind = self.many(kind)?;
            self.skip_origin()?;
            names.push((name, self.new_name('v')));
            takes.push(Taken { kind, way });
        }
        self.skip_origin()?;
        let all = self.functions.entry(name).or_default();
        let is_same = |known: &&Function| {
            let kinds = known.takes.iter().zip(&takes);
            known.takes.len() == takes.len() && kinds.into_iter().all(|(a, b)| a.kind == b.kind)
        };
        // It can be announced before it is there.
        let known = all.iter().find(is_same).map(|known| known.text.clone());
        let text = known.unwrap_or_else(|| {
            self.count += 1;
            let text = format!("f{}", self.count);
            all.push(Function {
                text: text.clone(),
                takes: takes.clone(),
                gives: gives.clone(),
            });
            text
        });
        let listed: Vec<_> = takes
            .iter()
            .zip(&names)
            .map(|(taken, (_, name))| {
                let way = match taken.way {
                    Way::In => "",
                    Way::Out => "out ",
                    Way::InOut => "inout ",
                };
                format!("{way}{} {name}", taken.kind.name())
            })
            .collect();
        let head = format!("{} {text}({})", gives.name(), listed.join(","));
        if self.take(";") {
            line(&mut self.done, format_args!("{head};"));
            return Ok(());
        }
        self.gives = gives;
        self.body.clear();
        self.asides.clear();
        self.scopes.push(HashMap::new());
        let mut starts = String::new();
        for (taken, (name, text)) in takes.into_iter().zip(names) {
            if taken.way == Way::Out {
                if let Some(nothing) = taken.kind.nothing(&self.records) {
                    let _ = write!(starts, "{text}={nothing};");
                }
            }
            let named = Named {
                text,
                kind: taken.kind,
                value: None,
                global: None,
            };
            self.declare(&name, named);
        }
        self.block()?;
        self.scopes.pop();
        let last = match self.gives.nothing(&self.records) {
            // Some compilers want to see an end to every function.
            Some(nothing) => format!("return {nothing};"),
            None => String::new(),
        };
        let (asides, body) = (
            std::mem::take(&mut self.asides),
            std::mem::take(&mut self.body),
        );
        line(
            &mut self.done,
            format_args!("{head}{{{asides}{starts}\n{body}{last}}}"),
        );
        Ok(())
    }

    // --- Inside of functions ---

    /// What is between two curly brackets.
    fn block(&mut self) -> Outcome {
        self.want("{")?;
        self.scopes.push(HashMap::new());
        while !self.take("}") {
            if self.next().is_none() {
                return Err("A bracket is not closed.".into());
            }
            self.statement()?;
        }
        self.scopes.pop();
        Ok(())
    }

    fn statement(&mut self) -> Outcome {
        self.deeper(Self::any_statement)
    }

    fn any_statement(&mut self) -> Outcome {
        while self.is("[") {
            self.skip("[", "]")?;
        }
        if self.is("{") {
            self.write("{\n");
            self.block()?;
            self.write("}\n");
            return Ok(());
        }
        if self.take(";") {
            return Ok(());
        }
        let is_declared = |after: Option<&Word>| after.is_some_and(|word| word.name().is_some());
        let before = self.at;
        let is_fixed = self.skip_manners();
        if self.at > before || self.is_kind() && is_declared(self.after(1)) {
            self.locals(is_fixed)?;
            return self.want(";");
        }
        match self.next().and_then(Word::name) {
            Some("if") => self.when(),
            Some("for") => self.each_round(),
            Some("while") => {
                self.at += 1;
                self.want("(")?;
                let rounds = self.rounds();
                self.write(format!("for(;{rounds}++<{MOST_ROUNDS};){{\n"));
                let is_on = self.condition()?;
                self.want(")")?;
                self.write(format!("if(!{is_on})break;\n"));
                self.statement()?;
                self.write("}\n");
                Ok(())
            }
            Some("do") => self.until(),
            Some("return") => {
                self.at += 1;
                if self.take(";") {
                    let nothing = self.gives.nothing(&self.records).unwrap_or_default();
                    self.write(format!("return {nothing};\n"));
                    return Ok(());
                }
                let value = self.expression()?.to(&self.gives)?;
                self.write(format!("return {value};\n"));
                self.want(";")
            }
            Some(word @ ("break" | "continue" | "discard")) => {
                self.at += 1;
                self.write(format!("{word};\n"));
                self.want(";")
            }
            Some(word @ ("switch" | "goto" | "asm" | "case")) => {
                Err(format!("'{word}' is not known."))
            }
            _ => {
                let term = self.expression()?;
                self.write(format!("{};\n", term.text));
                self.want(";")
            }
        }
    }

    /// A number that counts how often a loop went around.
    fn rounds(&mut self) -> String {
        let rounds = self.new_name('n');
        self.write(format!("int {rounds}=0;\n"));
        rounds
    }

    fn condition(&mut self) -> Outcome<String> {
        self.expression()?.to(&BOOL)
    }

    fn when(&mut self) -> Outcome {
        self.at += 1;
        self.want("(")?;
        let is_met = self.condition()?;
        self.want(")")?;
        self.write(format!("if({is_met}){{\n"));
        self.inner()?;
        self.write("}\n");
        if self.take_word("else") {
            self.write("else{\n");
            self.inner()?;
            self.write("}\n");
        }
        Ok(())
    }

    /// A statement by itself, which can declare what nobody else knows.
    fn inner(&mut self) -> Outcome {
        self.scopes.push(HashMap::new());
        self.statement()?;
        self.scopes.pop();
        Ok(())
    }

    fn each_round(&mut self) -> Outcome {
        self.at += 1;
        self.want("(")?;
        // What is declared here was still known after the loop.
        if !self.is(";") {
            let is_fixed = self.skip_manners();
            if self.is_kind() {
                self.locals(is_fixed)?;
            } else {
                let start = self.expression()?.text;
                self.write(format!("{start};\n"));
            }
        }
        self.want(";")?;
        let is_on = if self.is(";") {
            "true".to_owned()
        } else {
            self.condition()?
        };
        self.want(";")?;
        let step = if self.is(")") {
            String::new()
        } else {
            self.expression()?.text
        };
        self.want(")")?;
        let rounds = self.rounds();
        let comma = if step.is_empty() { "" } else { "," };
        self.write(format!(
            "for(;{is_on}&&{rounds}<{MOST_ROUNDS};{rounds}++{comma}{step}){{\n"
        ));
        self.inner()?;
        self.write("}\n");
        Ok(())
    }

    fn until(&mut self) -> Outcome {
        self.at += 1;
        let rounds = self.rounds();
        self.write("do{\n");
        self.inner()?;
        if !self.take_word("while") {
            return Err("'while' was expected.".into());
        }
        self.want("(")?;
        let is_on = self.condition()?;
        self.want(")")?;
        self.write(format!("}}while({is_on}&&{rounds}++<{MOST_ROUNDS});\n"));
        self.want(";")
    }

    fn locals(&mut self, is_fixed: bool) -> Outcome {
        let kind = self.kind()?;
        loop {
            let name = self.name()?.to_owned();
            let mut kind = self.many(kind.clone())?;
            self.skip_origin()?;
            let (start, value) = if self.take("=") {
                let term;
                (term, kind) = self.start(kind)?;
                (term.text, term.value.filter(|_| is_fixed))
            } else {
                let nothing = kind.nothing(&self.records);
                (nothing.ok_or("This cannot be declared here.")?, None)
            };
            let text = self.new_name('v');
            self.write(format!("{} {text}={start};\n", kind.name()));
            let named = Named {
                text,
                kind,
                value,
                global: None,
            };
            self.declare(&name, named);
            if !self.take(",") {
                return Ok(());
            }
        }
    }

    /// What something starts as. How long it is can depend on that.
    fn start(&mut self, mut kind: Kind) -> Outcome<(Term, Kind)> {
        if !self.is("{") {
            let term = self.assignment()?;
            let text = term.to(&kind)?;
            let value = term
                .value
                .filter(|_| kind == INT || kind.number() == Some((Base::Uint, Shape::One)));
            let is_place = false;
            let start = Term {
                text,
                kind: kind.clone(),
                is_place,
                value,
            };
            return Ok((start, kind));
        }
        let mut listed = Vec::new();
        self.listed(&mut listed)?;
        let mut parts = Vec::new();
        for term in &listed {
            term.parts(&self.records, &mut parts);
        }
        if let Kind::Array(of, count @ 0) = &mut kind {
            *count = parts.len() / of.count(&self.records).max(1);
        }
        if parts.len() < kind.count(&self.records) {
            return Err("There are too few values between { and }.".into());
        }
        let text = gathered(&kind, &self.records, &mut parts.into_iter())?;
        Ok((Term::new(text, kind.clone()), kind))
    }

    fn listed(&mut self, listed: &mut Vec<Term>) -> Outcome {
        self.want("{")?;
        while !self.take("}") {
            if self.is("{") {
                self.deeper(|writer| writer.listed(listed))?;
            } else {
                listed.push(self.assignment()?);
            }
            if !self.take(",") && !self.is("}") {
                return Err("',' was expected.".into());
            }
        }
        Ok(())
    }

    // --- What is worth something ---

    fn expression(&mut self) -> Outcome<Term> {
        let mut term = self.assignment()?;
        while self.take(",") {
            let next = self.assignment()?;
            term = Term::new(format!("({},{})", term.text, next.text), next.kind);
        }
        Ok(term)
    }

    fn assignment(&mut self) -> Outcome<Term> {
        self.deeper(Self::any_assignment)
    }

    fn any_assignment(&mut self) -> Outcome<Term> {
        let place = self.ternary()?;
        let Some(Word::Sign(sign)) = self.next() else {
            return Ok(place);
        };
        let sum = match *sign {
            "=" => "",
            "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^=" | "<<=" | ">>=" => {
                &sign[..sign.len() - 1]
            }
            _ => return Ok(place),
        };
        self.at += 1;
        let mut value = self.assignment()?;
        if !sum.is_empty() {
            value = self.sum(sum, &place, &value)?;
        }
        let text = format!("({})", put(&place, &value)?);
        Ok(Term::new(text, place.kind))
    }

    fn ternary(&mut self) -> Outcome<Term> {
        let condition = self.sums(0)?;
        if !self.take("?") {
            return Ok(condition);
        }
        let first = self.assignment()?;
        self.want(":")?;
        let second = self.assignment()?;
        choice(&condition, &first, &second)
    }

    /// Everything with a sign between two values. The stronger ones are taken together first.
    fn sums(&mut self, weakest: u8) -> Outcome<Term> {
        let mut left = self.unary()?;
        while let Some(Word::Sign(sign)) = self.next() {
            let strength = match *sign {
                "||" => 1,
                "&&" => 2,
                "|" => 3,
                "^" => 4,
                "&" => 5,
                "==" | "!=" => 6,
                "<" | ">" | "<=" | ">=" => 7,
                "<<" | ">>" => 8,
                "+" | "-" => 9,
                "*" | "/" | "%" => 10,
                _ => break,
            };
            if strength <= weakest {
                break;
            }
            self.at += 1;
            let right = self.deeper(|writer| writer.sums(strength))?;
            left = self.sum(sign, &left, &right)?;
        }
        Ok(left)
    }

    #[allow(clippy::unused_self)] // It reads better among the others.
    fn sum(&self, sign: &str, left: &Term, right: &Term) -> Outcome<Term> {
        let (base, shape) = together(left, right)?;
        let is_row = matches!(shape, Shape::Row(_));
        let both = |kind: &Kind| Ok::<_, String>((left.to(kind)?, right.to(kind)?));
        if let "&&" | "||" = sign {
            let kind = Kind::Number(Base::Bool, shape);
            let (a, b) = both(&kind)?;
            let text = match (is_row, sign) {
                (false, _) => format!("({a}{sign}{b})"),
                (true, "&&") => format!("both({a},{b})"),
                _ => format!("either({a},{b})"),
            };
            return Ok(Term::new(text, kind));
        }
        if let "==" | "!=" | "<" | ">" | "<=" | ">=" = sign {
            let is_same = matches!(sign, "==" | "!=");
            let base = if is_same { base } else { base.max(Base::Int) };
            let (a, b) = both(&Kind::Number(base, shape))?;
            let kind = Kind::Number(Base::Bool, shape);
            if shape == Shape::One {
                return Ok(Term::new(format!("({a}{sign}{b})"), kind));
            }
            if !is_row {
                return Err("Matrices cannot be compared.".into());
            }
            let name = match sign {
                "==" => "equal",
                "!=" => "notEqual",
                "<" => "lessThan",
                ">" => "greaterThan",
                "<=" => "lessThanEqual",
                _ => "greaterThanEqual",
            };
            return Ok(Term::new(format!("{name}({a},{b})"), kind));
        }
        let base = base.max(Base::Int);
        let kind = Kind::Number(base, shape);
        if let "&" | "|" | "^" | "<<" | ">>" = sign {
            if base == Base::Float {
                return Err(format!("'{sign}' takes whole numbers only."));
            }
            let (a, b) = both(&kind)?;
            return Ok(Term::new(format!("({a}{sign}{b})"), kind));
        }
        if sign == "%" && base == Base::Float {
            return known::call("fmod", &[left.clone(), right.clone()]);
        }
        // GLSL lets one number work with many, but not with others of another base.
        let as_is = |term: &Term| {
            let (_, own) = term.number()?;
            let own = if own == Shape::One { own } else { shape };
            term.to(&Kind::Number(base, own))
        };
        let (a, b) = (as_is(left)?, as_is(right)?);
        let is_matrix = |term: &Term| matches!(term.kind.number(), Some((_, Shape::Matrix(..))));
        let mut term = Term::new(
            if sign == "*" && is_matrix(left) && is_matrix(right) {
                format!("matrixCompMult({a},{b})")
            } else {
                format!("({a}{sign}{b})")
            },
            kind,
        );
        term.value = left.value.zip(right.value).and_then(|(a, b)| match sign {
            "+" => a.checked_add(b),
            "-" => a.checked_sub(b),
            "*" => a.checked_mul(b),
            "/" => a.checked_div(b),
            _ => a.checked_rem(b),
        });
        Ok(term)
    }

    fn unary(&mut self) -> Outcome<Term> {
        self.deeper(Self::any_unary)
    }

    fn any_unary(&mut self) -> Outcome<Term> {
        for sign in ["++", "--"] {
            if self.take(sign) {
                let place = self.unary()?;
                if !place.is_place {
                    return Err(format!("'{sign}' cannot be used here."));
                }
                return Ok(Term::new(format!("({sign}{})", place.text), place.kind));
            }
        }
        if self.take("+") {
            return self.unary();
        }
        if self.take("-") {
            let term = self.unary()?;
            let (base, shape) = term.number()?;
            let kind = Kind::Number(base.max(Base::Int), shape);
            let mut negative = Term::new(format!("(-{})", term.to(&kind)?), kind);
            negative.value = term.value.and_then(i64::checked_neg);
            return Ok(negative);
        }
        if self.take("!") {
            let term = self.unary()?;
            let (_, shape) = term.number()?;
            let kind = Kind::Number(Base::Bool, shape);
            let text = term.to(&kind)?;
            return match shape {
                Shape::One => Ok(Term::new(format!("(!{text})"), kind)),
                Shape::Row(_) => Ok(Term::new(format!("not({text})"), kind)),
                Shape::Matrix(..) => Err("'!' takes no matrix.".into()),
            };
        }
        if self.take("~") {
            let term = self.unary()?;
            let (_, shape) = term.number()?;
            let kind = Kind::Number(Base::Int, shape);
            return Ok(Term::new(format!("(~{})", term.to(&kind)?), kind));
        }
        // `(float3)x`
        if self.is("(") {
            let before = self.at;
            self.at += 1;
            self.skip_manners();
            if self.is_kind() && !self.after(1).is_some_and(|word| word.is("(")) {
                let kind = self.kind()?;
                let kind = self.many(kind)?;
                self.want(")")?;
                let term = self.unary()?;
                if let Kind::Record(_) | Kind::Array(..) = kind {
                    // `(Thing)0` is a thing with nothing in it.
                    let nothing = kind.nothing(&self.records).ok_or("This cannot be empty.")?;
                    let is_empty = term.kind != kind;
                    return Ok(Term::new(if is_empty { nothing } else { term.text }, kind));
                }
                let mut cast = Term::new(term.to(&kind)?, kind);
                cast.value = term.value.filter(|_| cast.kind == INT);
                return Ok(cast);
            }
            self.at = before;
        }
        self.postfix()
    }

    fn postfix(&mut self) -> Outcome<Term> {
        let mut term = self.primary()?;
        loop {
            if self.take(".") {
                let part = self.name()?;
                term = self.part(&term, part)?;
            } else if self.take("[") {
                let index = self.expression()?;
                self.want("]")?;
                let kind = match &term.kind {
                    Kind::Array(of, _) => Kind::clone(of),
                    Kind::Number(base, Shape::Row(_)) => Kind::Number(*base, Shape::One),
                    Kind::Number(base, Shape::Matrix(_, columns)) => {
                        Kind::Number(*base, row(*columns))
                    }
                    kind => return Err(format!("{} has no parts by number.", kind.name())),
                };
                let mut part = Term::new(format!("{}[{}]", term.text, index.to(&INT)?), kind);
                part.is_place = term.is_place;
                term = part;
            } else if self.is("++") || self.is("--") {
                let sign = if self.is("++") { "++" } else { "--" };
                self.at += 1;
                if !term.is_place {
                    return Err(format!("'{sign}' cannot be used here."));
                }
                term = Term::new(format!("({}{sign})", term.text), term.kind);
            } else {
                return Ok(term);
            }
        }
    }

    /// `v.xy`, `m._m01` or the field of a record.
    fn part(&self, term: &Term, part: &str) -> Outcome<Term> {
        let refused = || format!("{} has no '{part}'.", term.kind.name());
        let chosen = |text: String, kind: Kind, is_place: bool| Term {
            text,
            kind,
            is_place: is_place && term.is_place,
            value: None,
        };
        match &term.kind {
            Kind::Record(number) => {
                let fields = &self.records[*number].fields;
                let n = fields
                    .iter()
                    .position(|(name, _)| name == part)
                    .ok_or_else(refused)?;
                Ok(chosen(
                    format!("{}.m{n}", term.text),
                    fields[n].1.clone(),
                    true,
                ))
            }
            Kind::Number(base, Shape::Matrix(rows, columns)) => {
                let (first, step, zero) = if part.starts_with("_m") {
                    ("_m", 4, b'0')
                } else {
                    ("_", 3, b'1')
                };
                let bytes = part.as_bytes();
                if bytes.is_empty() || bytes.len() % step != 0 || bytes.len() / step > 4 {
                    return Err(refused());
                }
                let mut places = Vec::new();
                for place in bytes.chunks_exact(step) {
                    let digits = place.strip_prefix(first.as_bytes()).ok_or_else(refused)?;
                    let place = |n: usize| digits[n].checked_sub(zero).ok_or_else(refused);
                    let (row, column) = (place(0)?, place(1)?);
                    if row >= *rows || column >= *columns {
                        return Err(refused());
                    }
                    places.push(format!("{}[{row}][{column}]", term.text));
                }
                let kind = Kind::Number(*base, row(places.len() as u8));
                if let [place] = places.as_slice() {
                    return Ok(chosen(place.clone(), kind, true));
                }
                Ok(chosen(
                    format!("{}({})", kind.name(), places.join(",")),
                    kind,
                    false,
                ))
            }
            Kind::Number(base, shape) => {
                let names = if part.starts_with(['r', 'g', 'b', 'a']) {
                    "rgba"
                } else {
                    "xyzw"
                };
                let count = part.len();
                let is_there = |c| {
                    names
                        .find(c)
                        .is_some_and(|n| n < usize::from(shape.count()))
                };
                if count > 4 || !part.chars().all(is_there) {
                    return Err(refused());
                }
                let kind = Kind::Number(*base, row(count as u8));
                if *shape == Shape::One {
                    // GLSL takes nothing out of a single number.
                    let is_one = count == 1;
                    let text = if is_one {
                        term.text.clone()
                    } else {
                        format!("{}({})", kind.name(), term.text)
                    };
                    return Ok(chosen(text, kind, is_one));
                }
                let mut letters: Vec<_> = part.chars().collect();
                letters.sort_unstable();
                letters.dedup();
                Ok(chosen(
                    format!("{}.{part}", term.text),
                    kind,
                    letters.len() == count,
                ))
            }
            _ => Err(refused()),
        }
    }

    fn primary(&mut self) -> Outcome<Term> {
        let word = self.next().ok_or("It ends too early.")?;
        match word {
            Word::Whole(number) => {
                self.at += 1;
                let mut term = Term::new(&**number, INT);
                term.value = number.parse().ok();
                // The lowest one there is cannot be written without its sign.
                if number.starts_with('-') {
                    term.text = format!("({number})");
                }
                Ok(term)
            }
            Word::Real(number) => {
                self.at += 1;
                Ok(Term::new(&**number, FLOAT))
            }
            Word::Sign("(") => {
                self.at += 1;
                let mut term = self.expression()?;
                self.want(")")?;
                if !term.is_place && !term.text.starts_with('(') {
                    term.text = format!("({})", term.text);
                }
                Ok(term)
            }
            Word::Sign(sign) => Err(format!("'{sign}' was not expected.")),
            Word::Name(name) => {
                if let "true" | "false" = &**name {
                    self.at += 1;
                    return Ok(Term::new(&**name, BOOL));
                }
                if self.is_kind() {
                    return self.made();
                }
                self.at += 1;
                if self.is("(") {
                    return self.called(name);
                }
                let named = self
                    .find(name)
                    .ok_or_else(|| format!("'{name}' is not known."))?;
                let term = Term {
                    text: named.text.clone(),
                    kind: named.kind.clone(),
                    is_place: !matches!(named.kind, Kind::Sampler { .. } | Kind::Texture),
                    value: named.value,
                };
                let global = named.global;
                self.used.extend(global);
                Ok(term)
            }
        }
    }

    fn given(&mut self) -> Outcome<Vec<Term>> {
        self.want("(")?;
        let mut given = Vec::new();
        while !self.take(")") {
            if !given.is_empty() {
                self.want(",")?;
            }
            given.push(self.assignment()?);
        }
        Ok(given)
    }

    /// `float3(uv, 1)`
    fn made(&mut self) -> Outcome<Term> {
        let kind = self.kind()?;
        let given = self.given()?;
        let (_, shape) = kind.number().ok_or("This cannot be made here.")?;
        if let [one] = given.as_slice() {
            return Ok(Term::new(one.to(&kind)?, kind));
        }
        let wanted = shape.count();
        let (mut count, mut texts) = (0, Vec::new());
        for term in &given {
            let (_, shape) = term.number()?;
            if count >= wanted {
                break;
            }
            count += shape.count();
            match shape {
                Shape::Matrix(rows, _) => {
                    texts.extend((0..rows).map(|row| format!("{}[{row}]", term.text)));
                }
                _ => texts.push(term.text.clone()),
            }
        }
        if count < wanted {
            return Err(format!(
                "{} takes {wanted} numbers, not {count}.",
                kind.name()
            ));
        }
        Ok(Term::new(
            format!("{}({})", kind.name(), texts.join(",")),
            kind,
        ))
    }

    fn called(&mut self, name: &str) -> Outcome<Term> {
        let given = self.given()?;
        let distance = |function: &Function| {
            if function.takes.len() != given.len() {
                return None;
            }
            let pairs = function.takes.iter().zip(&given);
            pairs
                .map(|(taken, term)| term.kind.distance(&taken.kind))
                .sum::<Option<u32>>()
        };
        let own = self.functions.get(name);
        let nearest = own.and_then(|all| {
            let near = all
                .iter()
                .filter_map(|one| distance(one).map(|far| (far, one)));
            near.min_by_key(|(far, _)| *far).map(|(_, one)| one.clone())
        });
        let Some(function) = nearest else {
            if known::is_known(name) {
                return known::call(name, &given);
            }
            return Err(match own {
                Some(_) => format!("'{name}' does not take this."),
                None => format!("'{name}' is not known."),
            });
        };
        let (mut before, mut texts, mut after) = (String::new(), Vec::new(), String::new());
        for (taken, term) in function.takes.iter().zip(&given) {
            if taken.way == Way::In {
                texts.push(term.to(&taken.kind)?);
                continue;
            }
            if !term.is_place {
                return Err(format!("'{name}' needs a place to put something."));
            }
            if term.kind == taken.kind {
                texts.push(term.text.clone());
                continue;
            }
            // GLSL does not turn these into each other, so it goes through another place.
            let aside = self.new_name('t');
            let _ = write!(self.asides, "{} {aside};", taken.kind.name());
            if taken.way == Way::InOut {
                let _ = write!(before, "{aside}={},", term.to(&taken.kind)?);
            }
            let put = put(term, &Term::new(aside.clone(), taken.kind.clone()))?;
            let _ = write!(after, "{put},");
            texts.push(aside);
        }
        let call = format!("{}({})", function.text, texts.join(","));
        let gives = function.gives;
        if after.is_empty() {
            return Ok(Term::new(call, gives));
        }
        if gives == Kind::Void {
            let after = after.trim_end_matches(',');
            return Ok(Term::new(format!("({before}{call},{after})"), gives));
        }
        let kept = self.new_name('t');
        let _ = write!(self.asides, "{} {kept};", gives.name());
        Ok(Term::new(
            format!("({before}{kept}={call},{after}{kept})"),
            gives,
        ))
    }
}

/// One of two values, for each number by itself if there is a condition for each.
fn choice(condition: &Term, first: &Term, second: &Term) -> Outcome<Term> {
    let (_, asked) = condition.number()?;
    if first.kind == second.kind && asked == Shape::One {
        let text = format!("({}?{}:{})", condition.to(&BOOL)?, first.text, second.text);
        return Ok(Term::new(text, first.kind.clone()));
    }
    let (base, shape) = together(first, second)?;
    if asked == Shape::One {
        let kind = Kind::Number(base, shape);
        let (a, b) = (first.to(&kind)?, second.to(&kind)?);
        return Ok(Term::new(
            format!("({}?{a}:{b})", condition.to(&BOOL)?),
            kind,
        ));
    }
    let shape = match shape {
        Shape::One => asked,
        Shape::Row(count) => row(count.min(asked.count())),
        Shape::Matrix(..) => return Err("A matrix cannot be chosen by the number.".into()),
    };
    let conditions = condition.to(&Kind::Number(Base::Bool, shape))?;
    // Only these can be mixed this way in all versions of GLSL.
    let floats = Kind::Number(Base::Float, shape);
    let (a, b) = (first.to(&floats)?, second.to(&floats)?);
    let mixed = Term::new(format!("mix({b},{a},{conditions})"), floats);
    let kind = Kind::Number(base, shape);
    Ok(Term::new(mixed.to(&kind)?, kind))
}

/// The registers something is in, from the first. The numbers of a matrix are in there column by
/// column, and are given row by row.
fn registers(first: usize, shape: Shape) -> String {
    match shape {
        Shape::One => format!("{NUMBERS}[{first}].x"),
        Shape::Row(count) => format!("{NUMBERS}[{first}].{}", &"xyzw"[..usize::from(count)]),
        Shape::Matrix(rows, columns) => {
            let numbers = (0..rows).flat_map(|row| (0..columns).map(move |column| (row, column)));
            let numbers: Vec<_> = numbers
                .map(|(row, column)| format!("{NUMBERS}[{}][{row}]", first + usize::from(column)))
                .collect();
            numbers.join(",")
        }
    }
}

fn line(text: &mut String, line: std::fmt::Arguments<'_>) {
    // Writing to a string does not fail.
    let _ = writeln!(text, "{line}");
}

#[cfg(test)]
#[path = "glsl/tests.rs"]
mod tests;
