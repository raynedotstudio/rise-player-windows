//! The functions that HLSL has by itself, in GLSL.

use super::kinds::{floats, row, together, Base, Kind, Shape, Term, BOOL, FLOAT};

/// What GLSL does not have. It leaves open what comes of values that are no numbers, and drivers may
/// forget about them, so that `nothing`, which is one, is given from outside, and they are told by
/// their bits.
pub(super) const HELPERS: &str = "\
float rem(float a,float b){return b==0.0?0.0:a-b*trunc(a/b);}
vec2 rem(vec2 a,vec2 b){return vec2(rem(a.x,b.x),rem(a.y,b.y));}
vec3 rem(vec3 a,vec3 b){return vec3(rem(a.x,b.x),rem(a.y,b.y),rem(a.z,b.z));}
vec4 rem(vec4 a,vec4 b){return vec4(rem(a.x,b.x),rem(a.y,b.y),rem(a.z,b.z),rem(a.w,b.w));}
bvec2 both(bvec2 a,bvec2 b){return bvec2(a.x&&b.x,a.y&&b.y);}
bvec3 both(bvec3 a,bvec3 b){return bvec3(a.x&&b.x,a.y&&b.y,a.z&&b.z);}
bvec4 both(bvec4 a,bvec4 b){return bvec4(a.x&&b.x,a.y&&b.y,a.z&&b.z,a.w&&b.w);}
bvec2 either(bvec2 a,bvec2 b){return bvec2(a.x||b.x,a.y||b.y);}
bvec3 either(bvec3 a,bvec3 b){return bvec3(a.x||b.x,a.y||b.y,a.z||b.z);}
bvec4 either(bvec4 a,bvec4 b){return bvec4(a.x||b.x,a.y||b.y,a.z||b.z,a.w||b.w);}
vec4 lights(float a,float b,float m){return vec4(1.0,max(a,0.0),a>0.0&&b>0.0?pow(b,m):0.0,1.0);}
float cut(bool is_cut){if(is_cut)discard;return 0.0;}
uniform float nothing;
bool is_nothing(float x){return (floatBitsToUint(x)&0x7FFFFFFFu)>0x7F800000u;}
float held(float x){return is_nothing(x)?0.0:clamp(x,0.0,1.0);}
float root(float x){return x<0.0?nothing:sqrt(x);}
float power(float x,float y){return x<0.0?nothing:pow(x,y);}
bvec2 is_nothing(vec2 x){return bvec2(is_nothing(x.x),is_nothing(x.y));}
vec2 held(vec2 x){return vec2(held(x.x),held(x.y));}
vec2 root(vec2 x){return vec2(root(x.x),root(x.y));}
vec2 power(vec2 x,vec2 y){return vec2(power(x.x,y.x),power(x.y,y.y));}
bvec3 is_nothing(vec3 x){return bvec3(is_nothing(x.x),is_nothing(x.y),is_nothing(x.z));}
vec3 held(vec3 x){return vec3(held(x.x),held(x.y),held(x.z));}
vec3 root(vec3 x){return vec3(root(x.x),root(x.y),root(x.z));}
vec3 power(vec3 x,vec3 y){return vec3(power(x.x,y.x),power(x.y,y.y),power(x.z,y.z));}
bvec4 is_nothing(vec4 x){return bvec4(is_nothing(x.x),is_nothing(x.y),is_nothing(x.z),is_nothing(x.w));}
vec4 held(vec4 x){return vec4(held(x.x),held(x.y),held(x.z),held(x.w));}
vec4 root(vec4 x){return vec4(root(x.x),root(x.y),root(x.z),root(x.w));}
vec4 power(vec4 x,vec4 y){return vec4(power(x.x,y.x),power(x.y,y.y),power(x.z,y.z),power(x.w,y.w));}
float logs(float x){return x<0.0?nothing:log(x);}
float turn(float y,float x){return x==0.0&&y==0.0?nothing:atan(y,x);}
float most(float x,float y){return is_nothing(x)?y:is_nothing(y)?x:max(x,y);}
float least(float x,float y){return is_nothing(x)?y:is_nothing(y)?x:min(x,y);}
vec2 logs(vec2 x){return vec2(logs(x.x),logs(x.y));}
vec2 turn(vec2 x,vec2 y){return vec2(turn(x.x,y.x),turn(x.y,y.y));}
vec2 most(vec2 x,vec2 y){return vec2(most(x.x,y.x),most(x.y,y.y));}
vec2 least(vec2 x,vec2 y){return vec2(least(x.x,y.x),least(x.y,y.y));}
vec3 logs(vec3 x){return vec3(logs(x.x),logs(x.y),logs(x.z));}
vec3 turn(vec3 x,vec3 y){return vec3(turn(x.x,y.x),turn(x.y,y.y),turn(x.z,y.z));}
vec3 most(vec3 x,vec3 y){return vec3(most(x.x,y.x),most(x.y,y.y),most(x.z,y.z));}
vec3 least(vec3 x,vec3 y){return vec3(least(x.x,y.x),least(x.y,y.y),least(x.z,y.z));}
vec4 logs(vec4 x){return vec4(logs(x.x),logs(x.y),logs(x.z),logs(x.w));}
vec4 turn(vec4 x,vec4 y){return vec4(turn(x.x,y.x),turn(x.y,y.y),turn(x.z,y.z),turn(x.w,y.w));}
vec4 most(vec4 x,vec4 y){return vec4(most(x.x,y.x),most(x.y,y.y),most(x.z,y.z),most(x.w,y.w));}
vec4 least(vec4 x,vec4 y){return vec4(least(x.x,y.x),least(x.y,y.y),least(x.z,y.z),least(x.w,y.w));}
";

/// Worked out for each number, which is no whole one.
const EACH: [(&str, &str); 24] = [
    ("acos", "acos"),
    ("asin", "asin"),
    ("atan", "atan"),
    ("ceil", "ceil"),
    ("cos", "cos"),
    ("cosh", "cosh"),
    ("ddx", "dFdx"),
    ("ddy", "dFdy"),
    ("degrees", "degrees"),
    ("exp", "exp"),
    ("exp2", "exp2"),
    ("floor", "floor"),
    ("frac", "fract"),
    ("fwidth", "fwidth"),
    ("log", "logs"),
    ("log2", "1.4426950409*logs"),
    ("radians", "radians"),
    ("round", "roundEven"),
    ("rsqrt", "inversesqrt"),
    ("sin", "sin"),
    ("sinh", "sinh"),
    ("sqrt", "root"),
    ("tan", "tan"),
    ("tanh", "tanh"),
];

/// How many values each of the others takes.
const OTHERS: [(&str, usize); 51] = [
    ("abs", 1),
    ("all", 1),
    ("any", 1),
    ("atan2", 2),
    ("clamp", 3),
    ("clip", 1),
    ("cross", 2),
    ("determinant", 1),
    ("distance", 2),
    ("dot", 2),
    ("faceforward", 3),
    ("fmod", 2),
    ("frexp", 2),
    ("isfinite", 1),
    ("isinf", 1),
    ("isnan", 1),
    ("ldexp", 2),
    ("length", 1),
    ("lerp", 3),
    ("lit", 3),
    ("log10", 1),
    ("mad", 3),
    ("max", 2),
    ("min", 2),
    ("modf", 2),
    ("mul", 2),
    ("noise", 1),
    ("normalize", 1),
    ("pow", 2),
    ("reflect", 2),
    ("refract", 3),
    ("saturate", 1),
    ("sign", 1),
    ("sincos", 3),
    ("smoothstep", 3),
    ("step", 2),
    ("tex2D", 2),
    ("tex2Dbias", 2),
    ("tex2Dgrad", 4),
    ("tex2Dlod", 2),
    ("tex2Dproj", 2),
    ("tex3D", 2),
    ("tex3Dbias", 2),
    ("tex3Dgrad", 4),
    ("tex3Dlod", 2),
    ("tex3Dproj", 2),
    ("tex1D", 2),
    ("transpose", 1),
    ("trunc", 1),
    ("asfloat", 1),
    ("fma", 3),
];

pub(super) fn is_known(name: &str) -> bool {
    EACH.iter().any(|(known, _)| *known == name) || OTHERS.iter().any(|(known, _)| *known == name)
}

/// The shape of what is worked out from all of these together.
fn shape(given: &[Term]) -> Result<Shape, String> {
    let mut all = given.first().ok_or("Too few values are given.")?.clone();
    for next in &given[1..] {
        let (_, shape) = together(&all, next)?;
        all = Term::new("", Kind::Number(Base::Float, shape));
    }
    let (_, shape) = all.number()?;
    Ok(shape)
}

/// GLSL's functions take no matrices, so the rows of one are worked out by themselves.
fn by_row(
    base: Base,
    shape: Shape,
    given: &[Term],
    call: impl Fn(&[String]) -> String,
) -> Result<Term, String> {
    let kind = Kind::Number(base, shape);
    let whole: Result<Vec<_>, _> = given.iter().map(|term| term.to(&kind)).collect();
    let whole = whole?;
    let Shape::Matrix(rows, _) = shape else {
        return Ok(Term::new(call(&whole), kind));
    };
    let rows: Vec<_> = (0..rows)
        .map(|row| {
            let of_row: Vec<_> = whole.iter().map(|text| format!("{text}[{row}]")).collect();
            call(&of_row)
        })
        .collect();
    Ok(Term::new(
        format!("{}({})", kind.name(), rows.join(",")),
        kind,
    ))
}

/// Like [`by_row`], for numbers with a part after the point.
fn each(given: &[Term], call: impl Fn(&[String]) -> String) -> Result<Term, String> {
    by_row(Base::Float, shape(given)?, given, call)
}

/// Whole numbers stay whole.
fn each_as_it_is(name: &str, given: &[Term]) -> Result<Term, String> {
    let mut base = Base::Int;
    for term in given {
        base = base.max(term.number()?.0);
    }
    by_row(base, shape(given)?, given, |given| {
        format!("{name}({})", given.join(","))
    })
}

/// Rows of numbers of the same length, and that length.
fn rows(given: &[Term]) -> Result<(Vec<String>, u8), String> {
    let count = shape(given)?.count().min(4);
    let kind = floats(count);
    let rows: Result<Vec<_>, _> = given.iter().map(|term| term.to(&kind)).collect();
    Ok((rows?, count))
}

pub(super) fn call(name: &str, given: &[Term]) -> Result<Term, String> {
    if let Some((_, glsl)) = EACH.iter().find(|(known, _)| *known == name) {
        if given.len() != 1 {
            return Err(format!("'{name}' takes one value."));
        }
        return each(given, |x| format!("{glsl}({})", x[0]));
    }
    let takes = OTHERS.iter().find(|(known, _)| *known == name);
    let takes = takes.ok_or_else(|| format!("'{name}' is not known."))?.1;
    // `tex2D` can be told how fast its place changes, too.
    let is_graded = matches!(name, "tex2D" | "tex3D") && given.len() == 4;
    if given.len() != takes && !is_graded {
        return Err(format!(
            "'{name}' takes {takes} values, not {}.",
            given.len()
        ));
    }
    if name.starts_with("tex") {
        return sample(name, given);
    }
    let one = &given[0];
    match name {
        "abs" => each_as_it_is("abs", given),
        "max" | "min" | "clamp" => {
            let whole = each_as_it_is(name, given)?;
            if whole.number()?.0 != Base::Float {
                return Ok(whole);
            }
            // The other value, if one is no number.
            match name {
                "max" => each(given, |x| format!("most({},{})", x[0], x[1])),
                "min" => each(given, |x| format!("least({},{})", x[0], x[1])),
                _ => each(given, |x| {
                    format!("least(most({},{}),{})", x[0], x[1], x[2])
                }),
            }
        }
        "saturate" => each(given, |x| format!("held({})", x[0])),
        "trunc" => each(given, |x| format!("trunc({})", x[0])),
        "log10" => each(given, |x| format!("(logs({})*0.4342944819)", x[0])),
        "atan2" => each(given, |x| format!("turn({},{})", x[0], x[1])),
        "fmod" => each(given, |x| format!("rem({},{})", x[0], x[1])),
        "ldexp" => each(given, |x| format!("({}*exp2({}))", x[0], x[1])),
        "lerp" => each(given, |x| format!("mix({},{},{})", x[0], x[1], x[2])),
        "mad" | "fma" => each(given, |x| format!("({}*{}+{})", x[0], x[1], x[2])),
        "pow" => {
            // Direct3D's compiler multiplies instead, which also works for what is below 0.
            let times = given[1].value.map(|times| times as f32);
            let times = times.or_else(|| given[1].text.parse().ok());
            let times = times.filter(|times| times.fract() == 0.0 && (1.0..=16.0).contains(times));
            let Some(times) = times else {
                return each(given, |x| format!("power({},{})", x[0], x[1]));
            };
            let sign = if times % 2.0 == 0.0 { "1.0" } else { "sign(@)" };
            each(given, |x| {
                let sign = sign.replace('@', &x[0]);
                format!("({sign}*pow(abs({}),{}))", x[0], x[1])
            })
        }
        "smoothstep" => each(given, |x| format!("smoothstep({},{},{})", x[0], x[1], x[2])),
        "step" => each(given, |x| format!("step({},{})", x[0], x[1])),
        "asfloat" => each(given, |x| x[0].clone()),
        "noise" => Ok(Term::new("0.0", FLOAT)),
        "sign" => {
            let signs = each(given, |x| format!("sign({})", x[0]))?;
            let (_, shape) = signs.number()?;
            if matches!(shape, Shape::Matrix(..)) {
                return Ok(signs);
            }
            let whole = Kind::Number(Base::Int, shape);
            Ok(Term::new(signs.to(&whole)?, whole))
        }
        "isnan" | "isinf" | "isfinite" => {
            let (_, shape) = one.number()?;
            let shape = row(shape.count().min(4));
            let text = one.to(&Kind::Number(Base::Float, shape))?;
            let kind = Kind::Number(Base::Bool, shape);
            let test = |name: &str| {
                let name = if name == "isnan" { "is_nothing" } else { name };
                format!("{name}({text})")
            };
            Ok(match (name, shape) {
                ("isfinite", Shape::One) => {
                    Term::new(format!("(!({}||{}))", test("isnan"), test("isinf")), kind)
                }
                ("isfinite", _) => Term::new(
                    format!("not(either({},{}))", test("isnan"), test("isinf")),
                    kind,
                ),
                _ => Term::new(test(name), kind),
            })
        }
        "any" | "all" => {
            let (_, shape) = one.number()?;
            let count = shape.count();
            if count == 1 {
                return Ok(Term::new(one.to(&BOOL)?, BOOL));
            }
            if count > 4 {
                return Err(format!("'{name}' takes no matrix."));
            }
            let text = one.to(&Kind::Number(Base::Bool, row(count)))?;
            Ok(Term::new(format!("{name}({text})"), BOOL))
        }
        "clip" => {
            let (_, shape) = one.number()?;
            let count = shape.count().min(4);
            let text = one.to(&floats(count))?;
            Ok(Term::new(
                if count == 1 {
                    format!("cut({text}<0.0)")
                } else {
                    format!("cut(any(lessThan({text},vec{count}(0.0))))")
                },
                Kind::Void,
            ))
        }
        "cross" => {
            let (a, b) = (one.to(&floats(3))?, given[1].to(&floats(3))?);
            Ok(Term::new(format!("cross({a},{b})"), floats(3)))
        }
        "distance" | "dot" => {
            let (rows, _) = rows(given)?;
            Ok(Term::new(format!("{name}({},{})", rows[0], rows[1]), FLOAT))
        }
        "length" => Ok(Term::new(format!("length({})", rows(given)?.0[0]), FLOAT)),
        "normalize" => {
            let (rows, count) = rows(given)?;
            Ok(Term::new(format!("normalize({})", rows[0]), floats(count)))
        }
        "faceforward" | "reflect" => {
            let (rows, count) = rows(given)?;
            Ok(Term::new(
                format!("{name}({})", rows.join(",")),
                floats(count),
            ))
        }
        "refract" => {
            let (rows, count) = rows(&given[..2])?;
            let index = given[2].to(&FLOAT)?;
            let text = format!("refract({},{},{index})", rows[0], rows[1]);
            Ok(Term::new(text, floats(count)))
        }
        "lit" => {
            let given: Result<Vec<_>, _> = given.iter().map(|term| term.to(&FLOAT)).collect();
            Ok(Term::new(
                format!("lights({})", given?.join(",")),
                floats(4),
            ))
        }
        "determinant" => Ok(Term::new(format!("determinant({})", one.text), FLOAT)),
        "transpose" => match one.kind {
            Kind::Number(base, Shape::Matrix(rows, columns)) => Ok(Term::new(
                format!("transpose({})", one.text),
                Kind::Number(base, Shape::Matrix(columns, rows)),
            )),
            _ => Ok(one.clone()),
        },
        "mul" => multiplied(one, &given[1]),
        "sincos" => {
            let (sin, cos) = (call("sin", &given[..1])?, call("cos", &given[..1])?);
            let (sin, cos) = (put(&given[1], &sin)?, put(&given[2], &cos)?);
            Ok(Term::new(format!("({sin},{cos},0.0)"), Kind::Void))
        }
        "modf" => {
            let whole = each(&given[..1], |x| format!("trunc({})", x[0]))?;
            let part = each(&given[..1], |x| format!("({0}-trunc({0}))", x[0]))?;
            Ok(Term::new(
                format!("({},{})", put(&given[1], &whole)?, part.text),
                part.kind,
            ))
        }
        "frexp" => {
            // Powers of two, and what is left between a half and one.
            let power = each(&given[..1], |x| {
                format!("(floor(log2(max(abs({}),1e-37)))+1.0)", x[0])
            })?;
            let part = each(&[one.clone(), power.clone()], |x| {
                format!("({}*exp2(-{}))", x[0], x[1])
            })?;
            Ok(Term::new(
                format!("({},{})", put(&given[1], &power)?, part.text),
                part.kind,
            ))
        }
        _ => Err(format!("'{name}' is not known.")),
    }
}

/// Puts a value where one belongs.
pub(super) fn put(place: &Term, value: &Term) -> Result<String, String> {
    if !place.is_place {
        return Err("Something is put where nothing can be.".into());
    }
    Ok(format!("{}={}", place.text, value.to(&place.kind)?))
}

/// Both have the other's place in GLSL: see [`super::kinds`].
fn multiplied(a: &Term, b: &Term) -> Result<Term, String> {
    let ((_, a_shape), (_, b_shape)) = (a.number()?, b.number()?);
    let matrix = |rows, columns| Kind::Number(Base::Float, Shape::Matrix(rows, columns));
    Ok(match (a_shape, b_shape) {
        (Shape::Row(_), Shape::Row(_)) => return call("dot", &[a.clone(), b.clone()]),
        (Shape::Matrix(rows, columns), Shape::Row(_)) => {
            let b = b.to(&floats(columns))?;
            Term::new(format!("({b}*{})", a.text), floats(rows))
        }
        (Shape::Row(_), Shape::Matrix(rows, columns)) => {
            let a = a.to(&floats(rows))?;
            Term::new(format!("({}*{a})", b.text), floats(columns))
        }
        (Shape::Matrix(rows, inner), Shape::Matrix(other, columns)) => {
            let both = inner.min(other);
            let (a, b) = (a.to(&matrix(rows, both))?, b.to(&matrix(both, columns))?);
            Term::new(format!("({b}*{a})"), matrix(rows, columns))
        }
        (one, other) => {
            let shape = if one == Shape::One { other } else { one };
            let (a, b) = (floats_of(a)?, floats_of(b)?);
            Term::new(format!("({a}*{b})"), Kind::Number(Base::Float, shape))
        }
    })
}

/// The same numbers, with a part after the point.
fn floats_of(term: &Term) -> Result<String, String> {
    let (_, shape) = term.number()?;
    term.to(&Kind::Number(Base::Float, shape))
}

fn sample(name: &str, given: &[Term]) -> Result<Term, String> {
    let Kind::Sampler { is_cube } = given[0].kind else {
        return Err(format!("'{name}' reads a picture."));
    };
    if is_cube != name.starts_with("tex3D") {
        return Err(format!("'{name}' does not read this kind of picture."));
    }
    let picture = &given[0].text;
    let place = if name == "tex1D" {
        format!("vec2({},0.0)", given[1].to(&FLOAT)?)
    } else if name.ends_with("bias") || name.ends_with("lod") || name.ends_with("proj") {
        given[1].to(&floats(4))?
    } else {
        given[1].to(&floats(if is_cube { 3 } else { 2 }))?
    };
    let part = if is_cube { "xyz" } else { "xy" };
    let text = if given.len() == 4 {
        let way = floats(if is_cube { 3 } else { 2 });
        let (across, down) = (given[2].to(&way)?, given[3].to(&way)?);
        format!("textureGrad({picture},{place},{across},{down})")
    } else if name.ends_with("bias") {
        format!("texture({picture},{place}.{part},{place}.w)")
    } else if name.ends_with("lod") {
        format!("textureLod({picture},{place}.{part},{place}.w)")
    } else if name.ends_with("proj") {
        format!("texture({picture},{place}.{part}/{place}.w)")
    } else {
        format!("texture({picture},{place})")
    };
    Ok(Term::new(text, floats(4)))
}
