use super::*;
use crate::shader::{assemble, Source, Stage, ENTRY};

fn preset(text: &str) -> Result<Glsl, String> {
    let text = assemble(Stage::Composite, text, crate::dialect::modern).expect("a shader");
    translate(&text, ENTRY)
}

/// What a statement becomes, with `a` to `d` being `float` to `float4`, `i` an `int` and `m` a
/// `float3x3`.
fn becomes(statement: &str) -> String {
    let text = format!(
        "sampler2D s; void PS(float a, float2 b, float3 c, float4 d, int i, float3x3 m) {{\n\
         {statement}\n}}"
    );
    let words = words::read(&text).expect("words");
    let mut writer = Writer::new(&words);
    writer
        .whole()
        .unwrap_or_else(|problem| panic!("{problem}: {statement}"));
    let body = writer.done.lines().skip(1).collect::<Vec<_>>().join(" ");
    let body = body.strip_suffix("}").expect("its end").trim().to_owned();
    // The names are v2 to v7, after the sampler's.
    [
        ("v2", "a"),
        ("v3", "b"),
        ("v4", "c"),
        ("v5", "d"),
        ("v6", "i"),
        ("v7", "m"),
        ("g1", "s"),
    ]
    .iter()
    .fold(body, |body, (from, to)| body.replace(from, to))
}

#[test]
fn values_become_what_they_are_used_as() {
    for (hlsl, glsl) in [
        ("a = 1;", "(a=float(1));"),
        ("c = a;", "(c=vec3(a));"),
        ("b = d;", "(b=d.xy);"),
        ("c.xy += d;", "(c.xy=(c.xy+d.xy));"),
        ("a = c;", "(a=c.x);"),
        ("c = d * c;", "(c=(d.xyz*c));"),
        ("c = 2 * c;", "(c=(float(2)*c));"),
        ("a = 1 / 2;", "(a=float((1/2)));"),
        ("i = a * 2;", "(i=int((a*float(2))));"),
        ("c = a.xxx;", "(c=vec3(a));"),
        ("a = (a > 0.5) * 2;", "(a=float((int((a>0.5))*2)));"),
        ("c = (float3)a;", "(c=vec3(a));"),
        ("d = float4(b, 1, 0);", "(d=vec4(b,1,0));"),
        ("a = b[1];", "(a=b[1]);"),
        ("a = -!a;", "(a=float((-int((!bool(a))))));"),
        ("i = i % 3;", "(i=(i%3));"),
        ("a = a % 3;", "(a=rem(a,float(3)));"),
    ] {
        assert_eq!(becomes(hlsl), glsl, "{hlsl}");
    }
}

#[test]
fn what_is_compared_is_compared_for_each_number() {
    for (hlsl, glsl) in [
        ("a = a < 1 ? 2 : 3;", "(a=float(((a<float(1))?2:3)));"),
        (
            "c = c < a ? c : 0;",
            "(c=mix(vec3(0),c,lessThan(c,vec3(a))));",
        ),
        ("a = any(c == 0);", "(a=float(any(equal(c,vec3(0)))));"),
        (
            "a = a && i || 0;",
            "(a=float(((bool(a)&&bool(i))||bool(0))));",
        ),
        (
            "c = c > 0 && c < 1;",
            "(c=vec3(both(greaterThan(c,vec3(0)),lessThan(c,vec3(1)))));",
        ),
    ] {
        assert_eq!(becomes(hlsl), glsl, "{hlsl}");
    }
}

#[test]
fn matrices_are_the_other_way_around() {
    for (hlsl, glsl) in [
        ("c = mul(c, m);", "(c=(m*c));"),
        ("c = mul(m, c);", "(c=(c*m));"),
        (
            "b = mul(b, float2x2(a, 1, 2, a));",
            "(b=(mat2x2(a,1,2,a)*b));",
        ),
        ("m = mul(m, transpose(m));", "(m=(transpose(m)*m));"),
        ("m *= m;", "(m=matrixCompMult(m,m));"),
        ("a = m._m01 + m._21;", "(a=(m[0][1]+m[1][0]));"),
        ("c = m[2];", "(c=m[2]);"),
        ("m[0] = a;", "(m[0]=vec3(a));"),
        ("a = dot(c, d);", "(a=dot(c,d.xyz));"),
        ("a = mul(c, c);", "(a=dot(c,c));"),
    ] {
        assert_eq!(becomes(hlsl), glsl, "{hlsl}");
    }
}

#[test]
fn functions_are_found() {
    for (hlsl, glsl) in [
        ("c = lerp(c, 0, a);", "(c=mix(c,vec3(0),vec3(a)));"),
        ("c = tex2D(s, d);", "(c=texture(s,d.xy).xyz);"),
        (
            "c = tex2Dlod(s, float4(b, 0, 2)).xyz;",
            "(c=textureLod(s,vec4(b,0,2).xy,vec4(b,0,2).w).xyz);",
        ),
        ("a = saturate(i);", "(a=held(float(i)));"),
        ("i = max(i, 3);", "(i=max(i,3));"),
        ("a = sign(a) / 2;", "(a=float((int(sign(a))/2)));"),
        ("a = atan2(a, 1);", "(a=turn(a,float(1)));"),
        ("a = round(a) + frac(a);", "(a=(roundEven(a)+fract(a)));"),
        ("a = pow(a, 3);", "(a=(sign(a)*pow(abs(a),float(3))));"),
        ("a = pow(a, 0.5);", "(a=power(a,0.5));"),
        ("sincos(a, b.x, b.y);", "(b.x=sin(a),b.y=cos(a),0.0);"),
        ("clip(c - a);", "cut(any(lessThan((c-a),vec3(0.0))));"),
    ] {
        assert_eq!(becomes(hlsl), glsl, "{hlsl}");
    }
}

#[test]
fn loops_have_an_end() {
    assert_eq!(
        becomes("for (int n = 0; n < 3; n++) a += n; a = n;"),
        "int v9=0; int n10=0; for(;(v9<3)&&n10<1024;n10++,(v9++)){ (a=(a+float(v9))); } (a=float(v9));"
    );
    assert_eq!(
        becomes("while (a < 1) { a += 1; }"),
        "int n9=0; for(;n9++<1024;){ if(!(a<float(1)))break; { (a=(a+float(1))); } }"
    );
}

#[test]
fn lists_fill_what_they_are_for() {
    assert_eq!(
        becomes("const int n = 2; float2 l[n] = { {1, 2}, b }; a = l[1].y;"),
        "int v9=2; vec2[2] v10=vec2[2](vec2(float(1),float(2)),vec2(b.x,b.y)); (a=v10[1].y);"
    );
    assert!(becomes("float l[] = { 1, 2, 3 };").contains("float[3]"));
    assert!(becomes("float3x3 r = { c, c, c };").contains("mat3x3(c.x,c.y,c.z,"));
}

#[test]
fn a_function_is_chosen_by_what_it_is_given() {
    let text = "struct Pair { float2 a; float b; };\n\
                float two(float x) { return x * 2; }\nfloat3 two(float3 x) { return x * 2; }\n\
                void swap(inout float2 a, out float b) { b = a.x; a = a.yx; }\n\
                float over(Pair p) { return p.a.y / p.b; }\n\
                void PS(float4 a : COLOR, float4 b : TEXCOORD0, float2 c : TEXCOORD1, out float4 r) {\n\
                Pair p; p.a = c; p.b = 1; int whole; swap(p.a, whole);\n\
                r = float4(two(a), two(1) + whole + over(p)); }";
    let glsl = translate(text, ENTRY).expect("a shader").text;
    assert!(glsl.contains("struct r0{vec2 m0;float m1;};"), "{glsl}");
    // The whole number is no place for another, so it goes through one that is.
    assert!(glsl.contains("float t17;"), "{glsl}");
    assert!(glsl.contains("(f7(v15.m0,t17),v16=int(t17));"), "{glsl}");
}

#[test]
fn a_preset_says_what_it_wants_to_know() {
    let glsl = preset(
        "sampler2D sampler_pw_clouds; float own = 0.25; static const float2 far = {1, 2};\n\
         shader_body { ret = GetPixel(uv) * q5 + tex2D(sampler_pw_clouds, uv * far) * own;\n\
         ret += mul(tex3D(sampler_noisevol_lq, float3(uv, time)), rot_s1) * texsize_clouds; }",
    );
    // It never said how large that is.
    assert!(glsl.expect_err("an error").contains("texsize_clouds"));
    let glsl = preset(
        "sampler2D sampler_pw_clouds; float4 texsize_clouds; float own = 0.25;\n\
         shader_body { ret = GetPixel(uv) * q5 + tex2D(sampler_pw_clouds, uv) * own;\n\
         ret += mul(tex3D(sampler_noisevol_lq, float3(uv, time)), rot_s1) * texsize_clouds; }",
    )
    .expect("a shader");
    let names: Vec<_> = glsl
        .pictures
        .iter()
        .map(|(name, _, is_cube)| (&**name, *is_cube))
        .collect();
    assert_eq!(
        names,
        [
            ("sampler_main", false),
            ("sampler_noisevol_lq", true),
            ("sampler_pw_clouds", false)
        ]
    );
    assert_eq!(
        glsl.uniforms,
        [
            (Uniform::Constant(2), 0),
            (Uniform::Q(1), 1),
            (Uniform::Rotation(0), 2),
            (Uniform::Fixed(256.0), 5),
        ]
    );
    assert_eq!(glsl.registers, 6);
    assert_eq!(
        Uniform::named("texsize_main"),
        Some(Uniform::Size(Source::Main))
    );
}

#[test]
fn what_is_wrong_is_said() {
    for (text, problem) in [
        ("shader_body { ret = nothing; }", "'nothing'"),
        ("shader_body { ret = foo(1); }", "'foo'"),
        ("shader_body { ret = uv; }", "vec2"),
        ("shader_body { ret = 1 }", "';'"),
        ("shader_body { if (1) { ret = 1; }", "bracket"),
        ("shader_body { ret = tex2D(uv, uv); }", "tex2D"),
        ("shader_body { 1 = ret; }", "put"),
        ("shader_body { ret.q = 1; }", "'q'"),
        ("shader_body { float a[1000000]; }", "long"),
    ] {
        let error = preset(text).expect_err(text);
        assert!(error.contains(problem), "{text}: {error}");
    }
    let deep = |open: &str, close: &str| {
        format!(
            "shader_body {{ ret = {}1{}; }}",
            open.repeat(50_000),
            close.repeat(50_000)
        )
    };
    let texts = [
        deep("(", ")"),
        deep("-", ""),
        deep("1 ? 1 : ", ""),
        deep("abs(", ")"),
    ];
    // With as much room as presets are given.
    let thread = std::thread::Builder::new().stack_size(64 << 20);
    let thread = thread.spawn(move || texts.iter().all(|text| preset(text).is_err()));
    assert!(thread.expect("a thread").join().expect("no crash"));
}

/// Every shader in a folder of presets, by the preset's name. `RISE_PRESETS` says where they are.
#[cfg(windows)]
fn real_shaders() -> Vec<(String, Stage, String)> {
    let folder = std::env::var_os("RISE_PRESETS").expect("RISE_PRESETS");
    let files = std::fs::read_dir(folder)
        .expect("a folder")
        .flatten()
        .map(|file| file.path());
    let mut files: Vec<_> = files
        .filter(|file| file.extension().is_some_and(|end| end == "milk"))
        .collect();
    files.sort();
    let mut shaders = Vec::new();
    for file in files {
        let text = std::fs::read(&file).expect("a preset");
        let preset = crate::Preset::read(&String::from_utf8_lossy(&text));
        let name = file.file_stem().unwrap_or_default().to_string_lossy();
        for (stage, text) in [
            (Stage::Warp, preset.warp_shader),
            (Stage::Composite, preset.composite_shader),
        ] {
            shaders.extend(text.map(|text| (name.to_string(), stage, text)));
        }
    }
    shaders
}

/// What Direct3D's compiler takes has to be taken here too.
#[cfg(windows)]
#[test]
#[ignore = "needs a folder of presets"]
fn real_shaders_are_taken_as_by_direct3d() {
    use crate::d3d11::compile::compile_preset;
    let shaders = real_shaders();
    let next = std::sync::atomic::AtomicUsize::new(0);
    let counts = std::sync::Mutex::new([[0; 2]; 2]);
    std::thread::scope(|scope| {
        for _ in 0..4 {
            let work = || {
                while let Some((name, stage, text)) =
                    shaders.get(next.fetch_add(1, std::sync::atomic::Ordering::Relaxed))
                {
                    let theirs = compile_preset(*stage, text).1;
                    let ours =
                        crate::shader::either_way(*stage, text, |text| translate(text, ENTRY));
                    if theirs.is_some() != ours.is_err() {
                        println!(
                            "{name} {stage:?}\n  ours: {:?}\n  theirs: {theirs:?}",
                            ours.err()
                        );
                        counts.lock().unwrap()[usize::from(theirs.is_none())][0] += 1;
                    } else {
                        counts.lock().unwrap()[usize::from(theirs.is_none())][1] += 1;
                    }
                }
            };
            let thread = std::thread::Builder::new().stack_size(64 << 20);
            thread.spawn_scoped(scope, work).expect("a thread");
        }
    });
    let [[more, refused], [missed, taken]] = counts.into_inner().unwrap();
    println!("both take {taken}, both refuse {refused}, only we take {more}, only they {missed}");
    assert_eq!(missed, 0);
}
