//! The kinds of values that shaders work with, and how one becomes another.
//!
//! HLSL turns values into each other without being told to, and GLSL hardly ever does. A matrix
//! has the same name in both, but is the other way around: a row of HLSL is a column of GLSL. So
//! `m[1]` is the same in both, and what is multiplied changes places.

use std::fmt::Write;

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
pub(super) enum Base {
    Bool,
    Int,
    Uint,
    Float,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum Shape {
    One,
    /// Two to four.
    Row(u8),
    /// Rows and columns, of two to four each.
    Matrix(u8, u8),
}

impl Shape {
    pub(super) fn count(self) -> u8 {
        match self {
            Self::One => 1,
            Self::Row(count) => count,
            Self::Matrix(rows, columns) => rows * columns,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) enum Kind {
    Void,
    Number(Base, Shape),
    Sampler {
        is_cube: bool,
    },
    Array(Box<Kind>, usize),
    /// By its place in the list of them.
    Record(usize),
    /// What is only there for the older way to name samplers.
    Texture,
}

pub(super) const BOOL: Kind = Kind::Number(Base::Bool, Shape::One);
pub(super) const INT: Kind = Kind::Number(Base::Int, Shape::One);
pub(super) const FLOAT: Kind = Kind::Number(Base::Float, Shape::One);

pub(super) fn floats(count: u8) -> Kind {
    Kind::Number(Base::Float, row(count))
}

pub(super) fn row(count: u8) -> Shape {
    if count < 2 {
        Shape::One
    } else {
        Shape::Row(count)
    }
}

impl Kind {
    /// The kind with this name in HLSL.
    pub(super) fn named(name: &str) -> Option<Self> {
        let size = name
            .find(|c: char| c.is_ascii_digit())
            .unwrap_or(name.len());
        let (base, size) = name.split_at(size);
        let base = match base {
            "float" | "half" | "fixed" | "double" => Base::Float,
            "int" | "short" => Base::Int,
            "uint" | "dword" => Base::Uint,
            "bool" => Base::Bool,
            _ => {
                return match name {
                    "void" => Some(Self::Void),
                    "sampler" | "sampler2D" | "sampler2d" => Some(Self::Sampler { is_cube: false }),
                    "sampler3D" | "sampler3d" => Some(Self::Sampler { is_cube: true }),
                    "texture" | "texture2D" | "Texture2D" | "texture3D" => Some(Self::Texture),
                    "vector" => Some(floats(4)),
                    "matrix" => Some(Self::Number(Base::Float, Shape::Matrix(4, 4))),
                    _ => None,
                }
            }
        };
        let side = |digit: u8| (b'1'..=b'4').contains(&digit).then(|| digit - b'0');
        let shape = match *size.as_bytes() {
            [] => Shape::One,
            [count] => row(side(count)?),
            [rows, b'x', columns] => match (side(rows)?, side(columns)?) {
                (1, count) | (count, 1) => row(count),
                (rows, columns) => Shape::Matrix(rows, columns),
            },
            _ => return None,
        };
        // GLSL only has matrices of one base.
        let is_matrix = matches!(shape, Shape::Matrix(..));
        Some(Self::Number(
            if is_matrix { Base::Float } else { base },
            shape,
        ))
    }

    /// Its name in GLSL. Arrays and records are named by those who know them.
    pub(super) fn name(&self) -> String {
        match self {
            Self::Number(base, shape) => {
                let (one, many) = match base {
                    Base::Bool => ("bool", "bvec"),
                    Base::Int => ("int", "ivec"),
                    Base::Uint => ("uint", "uvec"),
                    Base::Float => ("float", "vec"),
                };
                match shape {
                    Shape::One => one.into(),
                    Shape::Row(count) => format!("{many}{count}"),
                    Shape::Matrix(rows, columns) => format!("mat{rows}x{columns}"),
                }
            }
            Self::Sampler { is_cube: false } => "sampler2D".into(),
            Self::Sampler { is_cube: true } => "sampler3D".into(),
            Self::Record(number) => format!("r{number}"),
            Self::Array(of, count) => format!("{}[{count}]", of.name()),
            Self::Void | Self::Texture => "void".into(),
        }
    }

    pub(super) fn number(&self) -> Option<(Base, Shape)> {
        match self {
            Self::Number(base, shape) => Some((*base, *shape)),
            _ => None,
        }
    }

    /// How far a value is from being of another kind. None is one that cannot be.
    pub(super) fn distance(&self, to: &Self) -> Option<u32> {
        let (Some((base, shape)), Some((to_base, to_shape))) = (self.number(), to.number()) else {
            return (self == to).then_some(0);
        };
        let bases = u32::from(base != to_base);
        let shapes = match (shape, to_shape) {
            (from, to) if from == to => 0,
            (Shape::One, _) => 2,
            (_, Shape::One) => 20,
            (Shape::Row(from), Shape::Row(to)) if from > to => 10 + u32::from(from - to),
            (Shape::Matrix(a, b), Shape::Matrix(c, d)) if a >= c && b >= d => 10,
            (from, to) if from.count() == to.count() => 5,
            _ => return None,
        };
        Some(bases + shapes)
    }

    /// Nothing, of this kind. None for what cannot be nothing.
    pub(super) fn nothing(&self, records: &[Record]) -> Option<String> {
        Some(match self {
            Self::Number(Base::Bool, Shape::One) => "false".into(),
            Self::Number(Base::Bool, _) => format!("{}(false)", self.name()),
            Self::Number(..) => format!("{}(0)", self.name()),
            Self::Array(of, count) => {
                let one = of.nothing(records)?;
                format!("{}({})", self.name(), vec![one; *count].join(","))
            }
            Self::Record(number) => {
                let fields = records.get(*number)?.fields.iter();
                let fields: Option<Vec<_>> = fields.map(|field| field.1.nothing(records)).collect();
                format!("{}({})", self.name(), fields?.join(","))
            }
            Self::Void | Self::Sampler { .. } | Self::Texture => return None,
        })
    }

    /// How many numbers there are in it.
    pub(super) fn count(&self, records: &[Record]) -> usize {
        match self {
            Self::Number(_, shape) => usize::from(shape.count()),
            Self::Array(of, count) => of.count(records) * count,
            Self::Record(number) => records.get(*number).map_or(0, |record| {
                record
                    .fields
                    .iter()
                    .map(|field| field.1.count(records))
                    .sum()
            }),
            Self::Void | Self::Sampler { .. } | Self::Texture => 0,
        }
    }
}

/// Values that have names of their own.
#[derive(Debug)]
pub(super) struct Record {
    pub(super) name: String,
    pub(super) fields: Vec<(String, Kind)>,
}

/// Part of a shader that is worth something, in GLSL.
#[derive(Debug, Clone)]
pub(super) struct Term {
    /// As it is, a dot can follow it.
    pub(super) text: String,
    pub(super) kind: Kind,
    /// Whether it is a place that something can be put in.
    pub(super) is_place: bool,
    /// A whole number that is known already, as arrays have to be as long as one.
    pub(super) value: Option<i64>,
}

impl Term {
    pub(super) fn new(text: impl Into<String>, kind: Kind) -> Self {
        Self {
            text: text.into(),
            kind,
            is_place: false,
            value: None,
        }
    }

    pub(super) fn number(&self) -> Result<(Base, Shape), String> {
        self.kind
            .number()
            .ok_or_else(|| "A number was expected.".into())
    }

    /// The same as another kind.
    pub(super) fn to(&self, to: &Kind) -> Result<String, String> {
        if self.kind == *to {
            return Ok(self.text.clone());
        }
        let refused = || format!("{} cannot become {}.", self.kind.name(), to.name());
        self.kind.distance(to).ok_or_else(refused)?;
        let (Some((base, shape)), Some((to_base, to_shape))) = (self.kind.number(), to.number())
        else {
            return Err(refused());
        };
        let text = &self.text;
        if shape == to_shape || shape == Shape::One && matches!(to_shape, Shape::Row(_)) {
            return Ok(format!("{}({text})", to.name()));
        }
        let taken = match (shape, to_shape) {
            (Shape::One, Shape::Matrix(rows, columns)) => {
                let row = format!("vec{columns}({text})");
                return Ok(format!(
                    "{}({})",
                    to.name(),
                    vec![row; rows.into()].join(",")
                ));
            }
            (Shape::Matrix(..), Shape::One) => format!("{text}[0][0]"),
            (Shape::Row(_), Shape::One) => format!("{text}.x"),
            (Shape::Row(_), Shape::Row(count)) => {
                format!("{text}.{}", &"xyzw"[..usize::from(count)])
            }
            (Shape::Matrix(rows, _), Shape::Row(_)) => {
                let rows: Vec<_> = (0..rows).map(|row| format!("{text}[{row}]")).collect();
                return Ok(format!("{}({})", to.name(), rows.join(",")));
            }
            _ => return Ok(format!("{}({text})", to.name())),
        };
        Ok(if base == to_base {
            taken
        } else {
            format!("{}({taken})", to.name())
        })
    }

    /// Each number in it by itself.
    pub(super) fn parts(&self, records: &[Record], parts: &mut Vec<Self>) {
        match &self.kind {
            Kind::Number(base, shape) => {
                let one = Kind::Number(*base, Shape::One);
                match *shape {
                    Shape::One => parts.push(self.clone()),
                    Shape::Row(count) => {
                        let names = "xyzw"[..usize::from(count)].chars();
                        parts.extend(
                            names.map(|c| Self::new(format!("{}.{c}", self.text), one.clone())),
                        );
                    }
                    Shape::Matrix(rows, columns) => {
                        for n in 0..rows * columns {
                            let (row, column) = (n / columns, n % columns);
                            let text = format!("{}[{row}][{column}]", self.text);
                            parts.push(Self::new(text, one.clone()));
                        }
                    }
                }
            }
            Kind::Array(of, count) => {
                for n in 0..*count {
                    let part = Self::new(format!("{}[{n}]", self.text), Kind::clone(of));
                    part.parts(records, parts);
                }
            }
            Kind::Record(number) => {
                for (n, (_, kind)) in records[*number].fields.iter().enumerate() {
                    let part = Self::new(format!("{}.m{n}", self.text), kind.clone());
                    part.parts(records, parts);
                }
            }
            Kind::Void | Kind::Sampler { .. } | Kind::Texture => {}
        }
    }
}

/// A value of a kind from the numbers that are in it, one after the other.
pub(super) fn gathered(
    kind: &Kind,
    records: &[Record],
    parts: &mut impl Iterator<Item = Term>,
) -> Result<String, String> {
    let mut text = format!("{}(", kind.name());
    let mut add = |part: String| {
        let comma = if text.ends_with('(') { "" } else { "," };
        // Writing to a string does not fail.
        let _ = write!(text, "{comma}{part}");
    };
    match kind {
        Kind::Number(base, shape) => {
            let one = Kind::Number(*base, Shape::One);
            for _ in 0..shape.count() {
                let part = parts
                    .next()
                    .ok_or("There are too few values between { and }.")?;
                add(part.to(&one)?);
            }
        }
        Kind::Array(of, count) => {
            for _ in 0..*count {
                add(gathered(of, records, parts)?);
            }
        }
        Kind::Record(number) => {
            for (_, kind) in &records[*number].fields {
                add(gathered(kind, records, parts)?);
            }
        }
        Kind::Void | Kind::Sampler { .. } | Kind::Texture => {
            return Err("A value was expected.".into())
        }
    }
    text.push(')');
    Ok(text)
}

/// What two values become when they are worked with together: one becomes a row next to one, and of
/// rows, what the shorter does not have is left out.
pub(super) fn together(a: &Term, b: &Term) -> Result<(Base, Shape), String> {
    let ((a_base, a_shape), (b_base, b_shape)) = (a.number()?, b.number()?);
    let shape = match (a_shape, b_shape) {
        (Shape::One, other) | (other, Shape::One) => other,
        (Shape::Row(a), Shape::Row(b)) => Shape::Row(a.min(b)),
        (Shape::Matrix(a, b), Shape::Matrix(c, d)) => Shape::Matrix(a.min(c), b.min(d)),
        (Shape::Matrix(..), row) | (row, Shape::Matrix(..))
            if a_shape.count() == b_shape.count() =>
        {
            row
        }
        _ => {
            let (a, b) = (a.kind.name(), b.kind.name());
            return Err(format!("{a} and {b} do not go together."));
        }
    };
    let base = a_base.max(b_base);
    let is_matrix = matches!(shape, Shape::Matrix(..));
    Ok((if is_matrix { Base::Float } else { base }, shape))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn kind(name: &str) -> Kind {
        Kind::named(name).expect("a kind")
    }

    #[test]
    fn kinds_are_known_by_name() {
        for (hlsl, glsl) in [
            ("float", "float"),
            ("half3", "vec3"),
            ("int2", "ivec2"),
            ("bool4", "bvec4"),
            ("float4x3", "mat4x3"),
            ("float1x3", "vec3"),
            ("float1", "float"),
            ("sampler", "sampler2D"),
        ] {
            assert_eq!(kind(hlsl).name(), glsl);
        }
        for name in ["float5", "float3x", "floats", "", "vec2", "float22"] {
            assert_eq!(Kind::named(name), None, "{name}");
        }
    }

    #[test]
    fn values_become_others() {
        let becomes = |from: &str, to: &str| Term::new("v", kind(from)).to(&kind(to));
        for (from, to, text) in [
            ("float3", "float3", "v"),
            ("float4", "float2", "v.xy"),
            ("int4", "float2", "vec2(v.xy)"),
            ("float3", "float", "v.x"),
            ("float", "float3", "vec3(v)"),
            ("bool", "float", "float(v)"),
            ("float", "float2x3", "mat2x3(vec3(v),vec3(v))"),
            ("float2x2", "float4", "vec4(v[0],v[1])"),
            ("float4x3", "float3x3", "mat3x3(v)"),
            ("float2x2", "float", "v[0][0]"),
        ] {
            assert_eq!(becomes(from, to).as_deref(), Ok(text), "{from} to {to}");
        }
        assert!(becomes("float2", "float3").is_err());
        assert!(becomes("sampler", "float").is_err());
    }
}
