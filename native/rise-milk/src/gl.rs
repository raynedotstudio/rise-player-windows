//! Draws presets with OpenGL, on systems without Direct3D.

use crate::card::{Blend, Canvas, Made, Own, Picture as Wanted, Sight, Wants, SLOTS};
use crate::glsl::{self, Glsl};
use crate::mesh::Point;
use crate::noise::{self, Noise};
use crate::renderer::Renderer;
use crate::shader::{either_way, Sampler as Way, Stage, ENTRY};
use crate::sketch::{Join, Vertex};
use glow::HasContext;
use std::fmt::{self, Debug, Formatter};
use std::rc::Rc;

/// OpenGL out of sight. It belongs to the thread that opened it, and another that is opened there
/// takes its place. Copies are the same one.
#[derive(Clone)]
pub struct Card(Rc<Open>);

struct Open {
    gl: glow::Context,
    /// Goes after the functions that need it.
    context: rise_gl::Context,
    /// How points are given to shaders: nothing is remembered between draws.
    array: glow::VertexArray,
}

impl Debug for Card {
    fn fmt(&self, f: &mut Formatter<'_>) -> fmt::Result {
        f.debug_tuple("Card").field(&self.0.context).finish()
    }
}

/// Something of the graphics card's, which goes when nobody has it any more.
macro_rules! owned {
    ($($(#[$about:meta])* $name:ident: $kind:ty, $delete:ident;)*) => {$(
        $(#[$about])*
        pub struct $name {
            is: $kind,
            card: Card,
        }

        impl Debug for $name {
            fn fmt(&self, f: &mut Formatter<'_>) -> fmt::Result {
                f.debug_tuple(stringify!($name)).field(&self.is).finish()
            }
        }

        impl Drop for $name {
            fn drop(&mut self) {
                // SAFETY: It is of this context, and nobody else deletes it.
                unsafe { self.card.gl().$delete(self.is) };
            }
        }
    )*};
}

owned! {
    Texture: glow::Texture, delete_texture;
    Look: glow::Sampler, delete_sampler;
    Frame: glow::Framebuffer, delete_framebuffer;
    Buffer: glow::Buffer, delete_buffer;
    Program: glow::Program, delete_program;
}

#[derive(Debug, Clone)]
pub struct Picture {
    texture: Rc<Texture>,
    is_cube: bool,
}

#[derive(Debug)]
pub struct Target {
    frame: Frame,
    _texture: Rc<Texture>,
}

#[derive(Debug)]
pub struct Shader {
    program: Program,
    corners: Option<glow::UniformLocation>,
    numbers: Option<glow::UniformLocation>,
}

#[derive(Debug)]
pub struct Grid {
    points: Buffer,
    sources: Option<Buffer>,
    triangles: Buffer,
    count: i32,
}

impl Renderer<Card> {
    /// The renderer must stay on the card's thread.
    pub fn new(card: &Card) -> Result<Self, String> {
        Self::on(card.clone())
    }
}

impl Card {
    pub fn open() -> Result<Self, String> {
        let context = rise_gl::Context::open()?;
        // SAFETY: The context is the thread's current one, and its functions are what they are
        // called.
        let gl = unsafe { glow::Context::from_loader_function_cstr(|name| context.look_up(name)) };
        // SAFETY: Needs nothing.
        let array = unsafe { gl.create_vertex_array()? };
        Ok(Self(Rc::new(Open { gl, context, array })))
    }

    fn gl(&self) -> &glow::Context {
        &self.0.gl
    }

    /// Something to draw on.
    pub fn canvas(&self, size: [u32; 2]) -> Result<Canvas<Self>, String> {
        let gl = self.gl();
        let texture = self.texture()?;
        // SAFETY: There is no data, and all objects are of this context.
        let frame = unsafe {
            gl.bind_texture(glow::TEXTURE_2D, Some(texture.is));
            gl.tex_image_2d(
                glow::TEXTURE_2D,
                0,
                glow::RGBA8 as i32,
                size[0] as i32,
                size[1] as i32,
                0,
                glow::RGBA,
                glow::UNSIGNED_BYTE,
                glow::PixelUnpackData::Slice(None),
            );
            gl.tex_parameter_i32(glow::TEXTURE_2D, glow::TEXTURE_MAX_LEVEL, 0);
            let frame = Frame {
                is: gl.create_framebuffer()?,
                card: self.clone(),
            };
            gl.bind_framebuffer(glow::FRAMEBUFFER, Some(frame.is));
            gl.framebuffer_texture_2d(
                glow::FRAMEBUFFER,
                glow::COLOR_ATTACHMENT0,
                glow::TEXTURE_2D,
                Some(texture.is),
                0,
            );
            if gl.check_framebuffer_status(glow::FRAMEBUFFER) != glow::FRAMEBUFFER_COMPLETE {
                return Err("OpenGL cannot draw on a picture.".into());
            }
            frame
        };
        let texture = Rc::new(texture);
        let canvas = Canvas {
            picture: Picture {
                texture: Rc::clone(&texture),
                is_cube: false,
            },
            target: Target {
                frame,
                _texture: texture,
            },
            size,
        };
        crate::card::Card::clear(self, &canvas.target);
        Ok(canvas)
    }

    /// The colours of a canvas as `0xAARRGGBB`, row by row from the top.
    pub fn read(&self, canvas: &Canvas<Self>, pixels: &mut Vec<u32>) {
        let [width, height] = canvas.size;
        let mut bytes = vec![0; width as usize * height as usize * 4];
        let gl = self.gl();
        // SAFETY: There is room for as many pixels as are read.
        unsafe {
            gl.bind_framebuffer(glow::FRAMEBUFFER, Some(canvas.target.frame.is));
            gl.pixel_store_i32(glow::PACK_ALIGNMENT, 4);
            gl.read_pixels(
                0,
                0,
                width as i32,
                height as i32,
                glow::RGBA,
                glow::UNSIGNED_BYTE,
                glow::PixelPackData::Slice(Some(&mut bytes)),
            );
        }
        pixels.clear();
        pixels.extend(
            bytes
                .chunks_exact(4)
                .map(|pixel| u32::from_be_bytes([pixel[3], pixel[0], pixel[1], pixel[2]])),
        );
    }

    fn texture(&self) -> Result<Texture, String> {
        Ok(Texture {
            // SAFETY: Needs nothing.
            is: unsafe { self.gl().create_texture()? },
            card: self.clone(),
        })
    }

    fn buffer(&self) -> Result<Buffer, String> {
        Ok(Buffer {
            // SAFETY: Needs nothing.
            is: unsafe { self.gl().create_buffer()? },
            card: self.clone(),
        })
    }

    fn write(&self, kind: u32, buffer: &Buffer, content: &[u8], usage: u32) {
        // SAFETY: The buffer is of this context, and the content lives until the call is over.
        // Without an array of its own, the list of triangles would change that of another.
        unsafe {
            self.gl().bind_vertex_array(Some(self.0.array));
            self.gl().bind_buffer(kind, Some(buffer.is));
            self.gl().buffer_data_u8_slice(kind, content, usage);
        }
    }

    fn head(&self) -> &'static str {
        if self.0.context.is_es() {
            "#version 300 es\nprecision highp float;\nprecision highp int;\n\
             precision highp sampler2D;\nprecision highp sampler3D;\n"
        } else {
            "#version 330 core\n"
        }
    }

    /// `corners` is which of the vertex shaders it is.
    fn shader(&self, corners: &str, pixels: &str) -> Result<Shader, String> {
        let gl = self.gl();
        let head = self.head();
        let corners = format!(
            "{head}#define {corners}\n{}",
            include_str!("shaders/fixed.vert")
        );
        let pixels = format!("{head}{pixels}");
        // SAFETY: All objects are of this context.
        unsafe {
            let program = Program {
                is: gl.create_program()?,
                card: self.clone(),
            };
            for (kind, text) in [
                (glow::VERTEX_SHADER, &corners),
                (glow::FRAGMENT_SHADER, &pixels),
            ] {
                let part = gl.create_shader(kind)?;
                gl.shader_source(part, text);
                gl.compile_shader(part);
                let problem =
                    (!gl.get_shader_compile_status(part)).then(|| gl.get_shader_info_log(part));
                gl.attach_shader(program.is, part);
                // It stays for as long as the program has it.
                gl.delete_shader(part);
                if let Some(problem) = problem {
                    return Err(problem.trim_end_matches(['\0', '\n']).to_owned());
                }
            }
            gl.link_program(program.is);
            if !gl.get_program_link_status(program.is) {
                return Err(gl.get_program_info_log(program.is));
            }
            Ok(Shader {
                corners: gl.get_uniform_location(program.is, "corners"),
                numbers: gl.get_uniform_location(program.is, glsl::NUMBERS),
                program,
            })
        }
    }

    /// The pictures of a program are always read from the same slots.
    fn name_slots<'a>(&self, shader: &Shader, names: impl Iterator<Item = &'a str>) {
        let gl = self.gl();
        // SAFETY: All of it is of this context.
        unsafe {
            gl.use_program(Some(shader.program.is));
            for (slot, name) in names.enumerate() {
                let place = gl.get_uniform_location(shader.program.is, name);
                gl.uniform_1_i32(place.as_ref(), slot as i32);
            }
            // What is no number, which drivers may leave out where they see it.
            let place = gl.get_uniform_location(shader.program.is, "nothing");
            gl.uniform_1_f32(place.as_ref(), f32::NAN);
        }
    }

    fn preset_shader(&self, stage: Stage, glsl: &Glsl) -> Result<(Shader, Wants), String> {
        if glsl.pictures.len() > SLOTS {
            return Err("It reads too many pictures.".into());
        }
        let corners = match stage {
            Stage::Warp => "WARP",
            Stage::Composite => "COMPOSITE",
        };
        let shader = self.shader(corners, &glsl.text)?;
        self.name_slots(&shader, glsl.pictures.iter().map(|(_, name, _)| &**name));
        let mut wants = Wants {
            registers: vec![[0.0; 4]; glsl.registers],
            uniforms: glsl.uniforms.clone(),
            ..Wants::default()
        };
        for (slot, (name, _, is_cube)) in glsl.pictures.iter().enumerate() {
            let way = Way::named(name);
            wants.pictures.push(Wanted {
                slot,
                source: way.source,
                name: way.name.to_ascii_lowercase(),
                is_cube: *is_cube,
            });
            wants.samplers.push((slot, way.wraps, way.is_smooth));
        }
        Ok((shader, wants))
    }

    /// The points a shader takes: where they are in `buffer`, by the shader's places for them.
    fn point_at(&self, buffer: &Buffer, stride: usize, parts: &[(u32, i32, bool, usize)]) {
        let gl = self.gl();
        // SAFETY: The buffer is of this context, and has what is said.
        unsafe {
            gl.bind_buffer(glow::ARRAY_BUFFER, Some(buffer.is));
            for &(place, count, is_colour, offset) in parts {
                let kind = if is_colour {
                    glow::UNSIGNED_BYTE
                } else {
                    glow::FLOAT
                };
                gl.enable_vertex_attrib_array(place);
                gl.vertex_attrib_pointer_f32(
                    place,
                    count,
                    kind,
                    is_colour,
                    stride as i32,
                    offset as i32,
                );
            }
        }
    }

    /// Only the first so many of the places have points from now on.
    fn begin(&self, places: u32) {
        let gl = self.gl();
        // SAFETY: There are at least 16 such places.
        unsafe {
            gl.bind_vertex_array(Some(self.0.array));
            for place in places..3 {
                gl.disable_vertex_attrib_array(place);
            }
        }
    }
}

/// Translates a preset's shader, with as much room as deeply nested ones need.
fn translate_all<const N: usize>(
    texts: [(Stage, Option<&str>); N],
) -> [Option<Result<Glsl, String>>; N] {
    const STACK: usize = 64 << 20;
    std::thread::scope(|scope| {
        texts
            .map(|(stage, text)| {
                let text = text?;
                let thread = std::thread::Builder::new().stack_size(STACK);
                thread
                    .spawn_scoped(scope, move || {
                        either_way(stage, text, |text| glsl::translate(text, ENTRY))
                    })
                    .ok()
            })
            .map(|thread| thread.and_then(|thread| thread.join().ok()))
    })
}

fn bytes_of<const N: usize>(numbers: impl Iterator<Item = [u8; N]>) -> Vec<u8> {
    numbers.flatten().collect()
}

#[allow(private_interfaces)]
impl crate::card::Card for Card {
    type Problem = String;
    type Shader = Shader;
    type Picture = Picture;
    type Sampler = Rc<Look>;
    type Target = Target;
    type Numbers = Vec<[f32; 4]>;
    type Grid = Grid;
    type Marks = Buffer;

    fn reset(&self) {
        let gl = self.gl();
        // SAFETY: Needs nothing.
        unsafe {
            for slot in 0..SLOTS as u32 {
                gl.bind_sampler(slot, None);
            }
            gl.disable(glow::BLEND);
            gl.disable(glow::CULL_FACE);
            gl.disable(glow::DEPTH_TEST);
            gl.disable(glow::SCISSOR_TEST);
            gl.disable(glow::DITHER);
        }
    }

    fn own_shader(&self, own: Own) -> Result<Shader, String> {
        let (corners, names) = match own {
            Own::PlainWarp => ("WARP", "#define GRID\n#define PLAIN_WARP\n"),
            Own::PlainComposite => ("COMPOSITE", "#define GRID\n#define PLAIN_COMPOSITE\n"),
            Own::MarkColour => ("MARK", "#define MARK_COLOUR\n"),
            Own::MarkPicture => ("MARK", "#define MARK_PICTURE\n"),
            Own::Copy => ("FULL", "#define MARK_PICTURE\n"),
            Own::BlurAcross => ("FULL", "#define BLUR_ACROSS\n"),
            Own::BlurDown => ("FULL", "#define BLUR_DOWN\n"),
        };
        let pixels = format!("{names}{}", include_str!("shaders/fixed.frag"));
        let shader = self.shader(corners, &pixels)?;
        self.name_slots(&shader, ["picture"].into_iter());
        Ok(shader)
    }

    fn preset_shaders<const N: usize>(
        &self,
        texts: [(Stage, Option<&str>); N],
    ) -> [Made<Shader>; N] {
        let mut stages = texts.map(|(stage, _)| stage).into_iter();
        translate_all(texts).map(|glsl| {
            let (Some(stage), Some(glsl)) = (stages.next(), glsl) else {
                return (None, Vec::new());
            };
            let made = glsl.and_then(|glsl| self.preset_shader(stage, &glsl));
            let problem = match made {
                Ok(made) => return (Some(made), Vec::new()),
                Err(problem) => format!("{stage:?} shader: {problem}"),
            };
            let instead = either_way(stage, stage.instead(), |text| glsl::translate(text, ENTRY))
                .and_then(|glsl| self.preset_shader(stage, &glsl));
            (instead.ok(), vec![problem])
        })
    }

    fn sampler(&self, wraps: bool, is_smooth: bool) -> Result<Rc<Look>, String> {
        let gl = self.gl();
        let edge = if wraps {
            glow::REPEAT
        } else {
            glow::CLAMP_TO_EDGE
        };
        let (near, far) = if is_smooth {
            (glow::LINEAR, glow::LINEAR_MIPMAP_LINEAR)
        } else {
            (glow::NEAREST, glow::NEAREST_MIPMAP_NEAREST)
        };
        // SAFETY: The sampler is of this context.
        unsafe {
            let sampler = gl.create_sampler()?;
            for (what, value) in [
                (glow::TEXTURE_WRAP_S, edge),
                (glow::TEXTURE_WRAP_T, edge),
                (glow::TEXTURE_WRAP_R, edge),
                (glow::TEXTURE_MAG_FILTER, near),
                (glow::TEXTURE_MIN_FILTER, far),
            ] {
                gl.sampler_parameter_i32(sampler, what, value as i32);
            }
            Ok(Rc::new(Look {
                is: sampler,
                card: self.clone(),
            }))
        }
    }

    fn noise(&self, noise: &Noise) -> Result<Picture, String> {
        let gl = self.gl();
        let texture = self.texture()?;
        let size = noise.size as i32;
        let is_cube = noise.depth > 1;
        // The first of the four bytes is red on all systems.
        let bytes = |pixels: &[u32]| bytes_of(pixels.iter().map(|pixel| pixel.to_le_bytes()));
        // SAFETY: There are as many pixels as each picture has.
        unsafe {
            if is_cube {
                gl.bind_texture(glow::TEXTURE_3D, Some(texture.is));
                gl.tex_image_3d(
                    glow::TEXTURE_3D,
                    0,
                    glow::RGBA8 as i32,
                    size,
                    size,
                    noise.depth as i32,
                    0,
                    glow::RGBA,
                    glow::UNSIGNED_BYTE,
                    glow::PixelUnpackData::Slice(Some(&bytes(&noise.pixels))),
                );
                gl.tex_parameter_i32(glow::TEXTURE_3D, glow::TEXTURE_MAX_LEVEL, 0);
            } else {
                gl.bind_texture(glow::TEXTURE_2D, Some(texture.is));
                let (mut pixels, mut side, mut level) = (noise.pixels.clone(), noise.size, 0);
                loop {
                    gl.tex_image_2d(
                        glow::TEXTURE_2D,
                        level,
                        glow::RGBA8 as i32,
                        side as i32,
                        side as i32,
                        0,
                        glow::RGBA,
                        glow::UNSIGNED_BYTE,
                        glow::PixelUnpackData::Slice(Some(&bytes(&pixels))),
                    );
                    if side <= 1 {
                        break;
                    }
                    pixels = noise::half(&pixels, side);
                    side /= 2;
                    level += 1;
                }
                gl.tex_parameter_i32(glow::TEXTURE_2D, glow::TEXTURE_MAX_LEVEL, level);
            }
        }
        Ok(Picture {
            texture: Rc::new(texture),
            is_cube,
        })
    }

    fn canvas(&self, size: [u32; 2]) -> Result<Canvas<Self>, String> {
        Self::canvas(self, size)
    }

    fn numbers(&self) -> Result<Vec<[f32; 4]>, String> {
        Ok(Vec::new())
    }

    fn write_numbers(
        &self,
        numbers: &mut Vec<[f32; 4]>,
        content: &[[f32; 4]],
    ) -> Result<(), String> {
        content.clone_into(numbers);
        Ok(())
    }

    fn grid(&self, points: &[Point], triangles: &[u16], has_sources: bool) -> Result<Grid, String> {
        let grid = Grid {
            points: self.buffer()?,
            sources: has_sources.then(|| self.buffer()).transpose()?,
            triangles: self.buffer()?,
            count: triangles.len() as i32,
        };
        let points = points
            .iter()
            .flat_map(|point| [point.at[0], point.at[1], point.radius, point.angle]);
        let points = bytes_of(points.map(f32::to_ne_bytes));
        self.write(
            glow::ARRAY_BUFFER,
            &grid.points,
            &points,
            glow::STATIC_DRAW,
        );
        let triangles = bytes_of(triangles.iter().map(|corner| corner.to_ne_bytes()));
        self.write(
            glow::ELEMENT_ARRAY_BUFFER,
            &grid.triangles,
            &triangles,
            glow::STATIC_DRAW,
        );
        Ok(grid)
    }

    fn write_sources(&self, grid: &mut Grid, sources: &[[f32; 2]]) -> Result<(), String> {
        if let Some(buffer) = &grid.sources {
            let sources = bytes_of(sources.iter().flatten().map(|part| part.to_ne_bytes()));
            self.write(glow::ARRAY_BUFFER, buffer, &sources, glow::STREAM_DRAW);
        }
        Ok(())
    }

    fn marks(&self) -> Result<Buffer, String> {
        self.buffer()
    }

    fn write_marks(&self, marks: &mut Buffer, vertices: &[Vertex]) -> Result<(), String> {
        let mut bytes = Vec::with_capacity(size_of_val(vertices));
        for vertex in vertices {
            for part in vertex.at.iter().chain(&vertex.texture) {
                bytes.extend(part.to_ne_bytes());
            }
            bytes.extend(vertex.colour);
        }
        self.write(glow::ARRAY_BUFFER, marks, &bytes, glow::STREAM_DRAW);
        Ok(())
    }

    fn clear(&self, target: &Target) {
        let gl = self.gl();
        // SAFETY: The target is of this context.
        unsafe {
            gl.bind_framebuffer(glow::FRAMEBUFFER, Some(target.frame.is));
            gl.disable(glow::SCISSOR_TEST);
            gl.color_mask(true, true, true, true);
            gl.clear_color(0.0, 0.0, 0.0, 1.0);
            gl.clear(glow::COLOR_BUFFER_BIT);
        }
    }

    fn aim(&self, target: &Target, [width, height]: [u32; 2]) {
        let gl = self.gl();
        // SAFETY: The target is of this context.
        unsafe {
            for slot in 0..SLOTS as u32 {
                gl.active_texture(glow::TEXTURE0 + slot);
                gl.bind_texture(glow::TEXTURE_2D, None);
            }
            gl.bind_framebuffer(glow::FRAMEBUFFER, Some(target.frame.is));
            gl.viewport(0, 0, width as i32, height as i32);
        }
    }

    fn set_blend(&self, blend: Blend) {
        let gl = self.gl();
        // SAFETY: Needs nothing.
        unsafe {
            // Pictures are never transparent themselves, but what covers all may say so.
            gl.color_mask(true, true, true, blend == Blend::None);
            if blend == Blend::None {
                gl.disable(glow::BLEND);
                return;
            }
            gl.enable(glow::BLEND);
            gl.blend_equation(glow::FUNC_ADD);
            let rest = if blend == Blend::Add {
                glow::ONE
            } else {
                glow::ONE_MINUS_SRC_ALPHA
            };
            gl.blend_func(glow::SRC_ALPHA, rest);
        }
    }

    fn look(&self, sight: &Sight<'_, Self>) {
        let gl = self.gl();
        // SAFETY: All of it is of this context.
        unsafe {
            gl.use_program(Some(sight.shader.program.is));
            for (place, numbers) in [
                (&sight.shader.corners, sight.corners),
                (&sight.shader.numbers, sight.numbers),
            ] {
                if let (Some(place), Some(numbers)) = (place, numbers) {
                    if !numbers.is_empty() {
                        gl.uniform_4_f32_slice(Some(place), numbers.as_flattened());
                    }
                }
            }
            for (slot, picture) in sight.pictures.iter().take(SLOTS).enumerate() {
                let Some(picture) = picture else { continue };
                let kind = if picture.is_cube {
                    glow::TEXTURE_3D
                } else {
                    glow::TEXTURE_2D
                };
                gl.active_texture(glow::TEXTURE0 + slot as u32);
                gl.bind_texture(kind, Some(picture.texture.is));
            }
            for (slot, sampler) in sight.samplers.iter().take(SLOTS).enumerate() {
                gl.bind_sampler(slot as u32, sampler.as_ref().map(|sampler| sampler.is));
            }
        }
    }

    fn draw_grid(&self, grid: &Grid) {
        self.begin(if grid.sources.is_some() { 2 } else { 1 });
        self.point_at(&grid.points, size_of::<Point>(), &[(0, 4, false, 0)]);
        if let Some(sources) = &grid.sources {
            self.point_at(sources, size_of::<[f32; 2]>(), &[(1, 2, false, 0)]);
        }
        let gl = self.gl();
        // SAFETY: The triangles are between points that the buffers have.
        unsafe {
            gl.bind_buffer(glow::ELEMENT_ARRAY_BUFFER, Some(grid.triangles.is));
            gl.draw_elements(glow::TRIANGLES, grid.count, glow::UNSIGNED_SHORT, 0);
        }
    }

    fn draw_marks(&self, marks: &Buffer, join: Join, first: u32, count: u32) {
        self.begin(3);
        self.point_at(
            marks,
            size_of::<Vertex>(),
            &[(0, 2, false, 0), (1, 2, false, 8), (2, 4, true, 16)],
        );
        let join = match join {
            Join::Points => glow::POINTS,
            Join::Lines => glow::LINES,
            Join::Path => glow::LINE_STRIP,
            Join::Triangles => glow::TRIANGLES,
        };
        // SAFETY: Sketches only draw vertices that they have.
        unsafe { self.gl().draw_arrays(join, first as i32, count as i32) };
    }

    fn fill(&self) {
        self.begin(0);
        // SAFETY: The shader makes its points itself.
        unsafe { self.gl().draw_arrays(glow::TRIANGLES, 0, 3) };
    }
}

impl Drop for Open {
    fn drop(&mut self) {
        // SAFETY: It is of this context, which goes after it.
        unsafe { self.gl.delete_vertex_array(self.array) };
    }
}

#[cfg(test)]
mod tests;
