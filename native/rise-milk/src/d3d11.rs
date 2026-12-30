//! Draws presets with Direct3D 11.

mod card;
pub(crate) mod compile;

use crate::adjust::Adjust;
use crate::blur;
use crate::mesh::{self, Aspect, Point};
use crate::noise;
use crate::preset::{Number, Numbers, Preset};
use crate::random::Random;
use crate::scene::{Frame, Scene};
use crate::shader::{Source, Stage};
use crate::sketch::{Join, Vertex};
use crate::sound::Listener;
use card::{Blend, Canvas, Card, Stream};
use compile::{compile_presets, Binary, Kind, Wants, SLOTS};
use rise_eel::Sound;
use windows::core::{s, Result};
use windows::Win32::Graphics::Direct3D::{
    D3D_PRIMITIVE_TOPOLOGY_LINELIST, D3D_PRIMITIVE_TOPOLOGY_LINESTRIP,
    D3D_PRIMITIVE_TOPOLOGY_POINTLIST, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
};
use windows::Win32::Graphics::Direct3D11::{
    ID3D11BlendState, ID3D11Buffer, ID3D11Device, ID3D11InputLayout, ID3D11PixelShader,
    ID3D11RasterizerState, ID3D11RenderTargetView, ID3D11SamplerState, ID3D11ShaderResourceView,
    ID3D11VertexShader, D3D11_BIND_CONSTANT_BUFFER, D3D11_BIND_INDEX_BUFFER,
    D3D11_BIND_VERTEX_BUFFER,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_FORMAT_R32G32B32A32_FLOAT, DXGI_FORMAT_R32G32_FLOAT, DXGI_FORMAT_R8G8B8A8_UNORM,
};

/// How wide or high the pictures are at most. Beyond that they are shown larger than they are.
const LONGEST: u32 = 2560;

/// Presets change with every picture, so that they must not get many more than they were made for.
const MOST_PER_SECOND: f64 = 60.0;

/// Draws presets on anything Direct3D 11 can draw on.
///
/// Drawing changes, and then clears, all state of the device's immediate context.
#[derive(Debug)]
pub struct Renderer {
    card: Card,
    tools: Tools,
    random: Random,
    clock: Clock,
    heard: Listener,
    /// The kinds of noise that were needed so far.
    noise: Vec<(&'static str, ID3D11ShaderResourceView)>,
    canvases: Option<Canvases>,
    show: Option<Show>,
    adjust: Adjust,
    problems: Vec<String>,
}

impl Renderer {
    /// The renderer must stay on the thread that uses the device's immediate context.
    pub fn new(device: &ID3D11Device) -> Result<Self> {
        let card = Card::new(device)?;
        let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH);
        Ok(Self {
            tools: Tools::new(&card)?,
            card,
            random: Random::new(now.map_or(1, |now| now.as_nanos() as u64)),
            clock: Clock::default(),
            heard: Listener::new(),
            noise: Vec::new(),
            canvases: None,
            show: None,
            adjust: Adjust::default(),
            problems: Vec::new(),
        })
    }

    /// Shows this preset from the next picture on. It starts with what is there now, as most
    /// presets look best with something to change.
    pub fn load(&mut self, preset: Preset) {
        self.problems.clear();
        let [warp, composite] = compile_presets([
            (Stage::Warp, preset.warp_shader.as_deref()),
            (Stage::Composite, preset.composite_shader.as_deref()),
        ])
        .map(|(binary, problem)| {
            self.problems.extend(problem);
            let program = self.program(&binary?);
            program
                .map_err(|problem| self.problems.push(problem.to_string()))
                .ok()
        });
        let levels = |program: &Option<Program>| {
            let wants = program.as_ref().map(|program| &program.wants);
            wants.map_or(0, Wants::blur_levels)
        };
        self.show = Some(Show {
            blur_passes: levels(&warp).max(levels(&composite)) * 2,
            scene: Scene::new(preset, self.random.next()),
            warp,
            composite,
        });
    }

    /// Draws the plain look of `MilkDrop` for a moment, so that the preset that was loaded has
    /// something to change. Some only change what they find, and would stay black. `target` is one
    /// that [`Renderer::draw`] is about to draw on.
    pub fn warm_up(
        &mut self,
        target: &ID3D11RenderTargetView,
        width: u32,
        height: u32,
    ) -> Result<()> {
        const PICTURES: u32 = 30;
        const PLAIN: &str = "fWaveAlpha=1\nzoom=1.02\nper_frame_1=wave_r=0.5+0.5*sin(time*3);\n\
                             per_frame_2=wave_mystery=0.4*sin(time*9);";
        let show = self.show.take();
        let problems = std::mem::take(&mut self.problems);
        self.load(Preset::read(PLAIN));
        let silence = Sound::default();
        let drawn = (0..PICTURES).try_for_each(|_| {
            let seconds = 1.0 / MOST_PER_SECOND as f32;
            self.draw(&silence, seconds, target, width, height)
        });
        self.show = show;
        self.problems = problems;
        // The preset starts as if nothing had been there before.
        self.clock = Clock::default();
        self.heard = Listener::new();
        drawn
    }

    /// Changes how presets look from the next picture on.
    pub fn adjust(&mut self, adjust: Adjust) {
        self.adjust = adjust;
    }

    /// What the shader compiler did not like about the preset that was loaded last.
    pub fn problems(&self) -> &[String] {
        &self.problems
    }

    /// Draws the next picture. `seconds` have gone by since the last.
    pub fn draw(
        &mut self,
        sound: &Sound,
        seconds: f32,
        target: &ID3D11RenderTargetView,
        width: u32,
        height: u32,
    ) -> Result<()> {
        if width == 0 || height == 0 {
            return Ok(());
        }
        let Some(show) = &mut self.show else {
            self.card.clear(target);
            return Ok(());
        };
        show.scene.adjust = self.adjust;
        self.heard.adjust = self.adjust;
        self.card.reset();
        self.card.set_rasterizer(&self.tools.rasterizer);
        let canvases = canvases(&self.card, &self.tools, &mut self.canvases, [width, height])?;
        canvases.set_blur_passes(&self.card, show.blur_passes)?;
        let mut work = Work {
            card: &self.card,
            tools: &mut self.tools,
            canvases,
            show,
            heard: &mut self.heard,
        };
        let is_new = !work.canvases.is_drawn || work.show.scene.is_new();
        if self.clock.wait(seconds) || is_new {
            work.advance(sound, &mut self.clock)?;
        }
        work.present(&self.clock, target, [width, height])?;
        self.card.reset();
        Ok(())
    }

    /// Everything that is needed to draw with a shader.
    fn program(&mut self, binary: &Binary) -> Result<Program> {
        let wants = Wants::of(binary)?;
        let mut program = Program {
            shader: self.card.pixel_shader(binary)?,
            numbers: Stream::new(D3D11_BIND_CONSTANT_BUFFER),
            pictures: [const { None }; SLOTS],
            samplers: [const { None }; SLOTS],
            wants,
        };
        for picture in &program.wants.pictures {
            if picture.source == Source::Named {
                let noise = self.noise(&picture.name, picture.is_cube)?;
                program.pictures[picture.slot] = Some(noise);
            }
        }
        for &(slot, wraps, is_smooth) in &program.wants.samplers {
            program.samplers[slot] = self.tools.sampler(wraps, is_smooth);
        }
        Ok(program)
    }

    /// The noise with this name, or another one for the pictures presets have but we do not.
    fn noise(&mut self, name: &str, is_cube: bool) -> Result<ID3D11ShaderResourceView> {
        let name = noise::known(name, is_cube);
        if let Some((_, noise)) = self.noise.iter().find(|(known, _)| *known == name) {
            return Ok(noise.clone());
        }
        let noise = self.card.noise(&noise::make(name, &mut self.random))?;
        self.noise.push((name, noise.clone()));
        Ok(noise)
    }
}

/// Counts the pictures and the time.
#[derive(Debug)]
struct Clock {
    count: u64,
    seconds: f64,
    /// Since the last picture that was worked out.
    waited: f64,
    /// The same, less what was too much for the pictures before.
    due: f64,
    fps: f64,
}

impl Default for Clock {
    fn default() -> Self {
        Self {
            count: 0,
            seconds: 0.0,
            waited: 0.0,
            due: 0.0,
            fps: MOST_PER_SECOND,
        }
    }
}

impl Clock {
    /// Whether it is time for the next picture.
    fn wait(&mut self, seconds: f32) -> bool {
        const PICTURE: f64 = 1.0 / MOST_PER_SECOND;
        // Longer than this is a pause, and not how fast pictures are drawn.
        const LONGEST: f64 = 1.0;
        let seconds = f64::from(seconds);
        if seconds > 0.0 {
            self.waited += seconds.min(LONGEST);
            self.due += seconds.min(LONGEST);
        }
        // Screens are not quite on time.
        if self.due < PICTURE * 0.95 {
            return false;
        }
        self.due = (self.due - PICTURE).clamp(0.0, PICTURE);
        true
    }

    /// Goes on to the next picture.
    fn step(&mut self) {
        if self.waited > 0.0 {
            // As slowly as `MilkDrop`, so that numbers do not jump.
            let part = if self.count < 10 { 0.5 } else { 0.05 };
            let fps = (1.0 / self.waited).clamp(1.0, MOST_PER_SECOND * 2.0);
            self.fps += (fps - self.fps) * part;
        }
        self.seconds += self.waited;
        self.waited = 0.0;
        self.count += 1;
    }

    fn frame(&self, [width, height]: [u32; 2]) -> Frame {
        Frame {
            count: self.count,
            seconds: self.seconds,
            fps: self.fps as f32,
            width,
            height,
        }
    }
}

/// The preset that is shown.
#[derive(Debug)]
struct Show {
    scene: Scene,
    /// None is how `MilkDrop` 1 draws.
    warp: Option<Program>,
    composite: Option<Program>,
    blur_passes: usize,
}

/// A preset's shader, and all it reads.
#[derive(Debug)]
struct Program {
    shader: ID3D11PixelShader,
    wants: Wants,
    numbers: Stream,
    /// Noise. What changes with every picture is filled in when it is drawn.
    pictures: [Option<ID3D11ShaderResourceView>; SLOTS],
    samplers: [Option<ID3D11SamplerState>; SLOTS],
}

impl Program {
    fn set(
        &mut self,
        card: &Card,
        canvases: &Canvases,
        scene: &mut Scene,
        frame: &Frame,
        heard: &Listener,
    ) -> Result<()> {
        for picture in &self.wants.pictures {
            let canvas = match picture.source {
                Source::Main => Some(&canvases.last),
                Source::Blur(level) => canvases.blurred.get(level * 2 + 1),
                Source::Named => continue,
            };
            self.pictures[picture.slot] = canvas.and_then(|canvas| canvas.picture.clone());
        }
        for &(uniform, first) in &self.wants.uniforms {
            if let Some(registers) = self.wants.registers.get_mut(first..) {
                scene.fill(uniform, frame, heard, &canvases.blur_sizes, registers);
            }
        }
        card.write(&mut self.numbers, &self.wants.registers)?;
        card.set_pixel_shader(&self.shader);
        card.set_pixel_numbers(&self.numbers);
        card.set_pictures(&self.pictures);
        card.set_samplers(&self.samplers);
        Ok(())
    }

    /// Lets go of the canvases, which may be replaced.
    fn release(&mut self) {
        for picture in &self.wants.pictures {
            if picture.source != Source::Named {
                self.pictures[picture.slot] = None;
            }
        }
    }
}

/// The pictures presets are drawn on.
#[derive(Debug)]
struct Canvases {
    size: [u32; 2],
    /// Whether there is anything on them.
    is_drawn: bool,
    last: Canvas,
    next: Canvas,
    blurred: Vec<Canvas>,
    blur_sizes: [[u32; 2]; blur::LEVELS * 2],
    grid: Grid,
}

/// The points that everything is drawn between. They depend on the shape of the picture.
#[derive(Debug)]
struct Grid {
    warp: Option<ID3D11Buffer>,
    composite: Option<ID3D11Buffer>,
    /// Half a pixel, as the vertex shaders have it.
    half: Option<ID3D11Buffer>,
}

impl Canvases {
    fn new(card: &Card, size: [u32; 2]) -> Result<Self> {
        let aspect = Aspect::of(size[0] as f32, size[1] as f32);
        let warp = mesh::split_points(&mesh::warp_points(aspect));
        let composite = mesh::composite_points(aspect);
        let [x, y] = size.map(|side| 1.0 / side as f32);
        let half = [[x, -y, x * 0.5, y * 0.5]];
        Ok(Self {
            size,
            is_drawn: false,
            last: card.canvas(size)?,
            next: card.canvas(size)?,
            blurred: Vec::new(),
            blur_sizes: blur::sizes(size[0], size[1]),
            grid: Grid {
                warp: Some(card.buffer(D3D11_BIND_VERTEX_BUFFER, &warp)?),
                composite: Some(card.buffer(D3D11_BIND_VERTEX_BUFFER, &composite)?),
                half: Some(card.buffer(D3D11_BIND_CONSTANT_BUFFER, &half)?),
            },
        })
    }

    fn set_blur_passes(&mut self, card: &Card, passes: usize) -> Result<()> {
        self.blurred.truncate(passes);
        for size in &self.blur_sizes[self.blurred.len()..passes] {
            self.blurred.push(card.canvas(*size)?);
        }
        Ok(())
    }
}

/// How large the canvases are for a target.
fn canvas_size([width, height]: [u32; 2]) -> [u32; 2] {
    let longest = width.max(height);
    if longest <= LONGEST {
        return [width, height];
    }
    let shrink = |side: u32| (u64::from(side) * u64::from(LONGEST) / u64::from(longest)).max(1);
    [shrink(width) as u32, shrink(height) as u32]
}

/// The canvases for a target. If it has another size than before, what was drawn is kept.
fn canvases<'a>(
    card: &Card,
    tools: &Tools,
    canvases: &'a mut Option<Canvases>,
    target: [u32; 2],
) -> Result<&'a mut Canvases> {
    let size = canvas_size(target);
    let old = canvases.take();
    let current = match old {
        Some(old) if old.size == size => old,
        old => {
            let new = Canvases::new(card, size)?;
            // The next picture is made at once, as only the last is kept.
            if let Some(old) = old {
                card.aim(&new.last.target, size);
                card.set_blend(None);
                card.set_vertex_shader(&tools.full, None);
                card.set_pixel_shader(&tools.mark_picture);
                card.set_pictures(&[old.last.picture]);
                card.set_samplers(&[tools.sampler(false, true)]);
                card.draw(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, 0, 3);
            }
            new
        }
    };
    Ok(canvases.insert(current))
}

/// What is the same for all presets.
#[derive(Debug)]
struct Tools {
    warp: ID3D11VertexShader,
    warp_layout: ID3D11InputLayout,
    composite: ID3D11VertexShader,
    composite_layout: ID3D11InputLayout,
    mark: ID3D11VertexShader,
    mark_layout: ID3D11InputLayout,
    full: ID3D11VertexShader,
    plain_warp: ID3D11PixelShader,
    plain_composite: ID3D11PixelShader,
    mark_colour: ID3D11PixelShader,
    mark_picture: ID3D11PixelShader,
    blur_across: ID3D11PixelShader,
    blur_down: ID3D11PixelShader,
    /// By whether they wrap, and whether they are smooth.
    samplers: [[Option<ID3D11SamplerState>; 2]; 2],
    opacity: ID3D11BlendState,
    add: ID3D11BlendState,
    rasterizer: ID3D11RasterizerState,
    warp_triangles: ID3D11Buffer,
    warp_count: u32,
    composite_triangles: ID3D11Buffer,
    composite_count: u32,
    vertices: Stream,
    /// Where each point of the warp grid comes from.
    sources: Stream,
    split: Vec<[f32; 2]>,
    vertex_numbers: Stream,
    pixel_numbers: Stream,
}

impl Tools {
    fn new(card: &Card) -> Result<Self> {
        let pixels = |entry| card.pixel_shader(&card.own_shader(entry, Kind::Pixel)?);
        let warp = card.own_shader(s!("warp_vertex"), Kind::Vertex)?;
        let composite = card.own_shader(s!("composite_vertex"), Kind::Vertex)?;
        let mark = card.own_shader(s!("mark_vertex"), Kind::Vertex)?;
        let full = card.own_shader(s!("full_vertex"), Kind::Vertex)?;
        let point = (s!("POINT"), DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 0);
        let warp_triangles = mesh::warp_triangles();
        let composite_triangles = mesh::composite_triangles();
        let sampler = |wraps, is_smooth| card.sampler(wraps, is_smooth).map(Some);
        Ok(Self {
            warp_layout: card.layout(
                &warp,
                &[point, (s!("SOURCE"), DXGI_FORMAT_R32G32_FLOAT, 1, 0)],
            )?,
            warp: card.vertex_shader(&warp)?,
            composite_layout: card.layout(&composite, &[point])?,
            composite: card.vertex_shader(&composite)?,
            mark_layout: card.layout(
                &mark,
                &[
                    (s!("POINT"), DXGI_FORMAT_R32G32_FLOAT, 0, 0),
                    (s!("TEXCOORD"), DXGI_FORMAT_R32G32_FLOAT, 0, 8),
                    (s!("COLOR"), DXGI_FORMAT_R8G8B8A8_UNORM, 0, 16),
                ],
            )?,
            mark: card.vertex_shader(&mark)?,
            full: card.vertex_shader(&full)?,
            plain_warp: pixels(s!("plain_warp"))?,
            plain_composite: pixels(s!("plain_composite"))?,
            mark_colour: pixels(s!("mark_colour"))?,
            mark_picture: pixels(s!("mark_picture"))?,
            blur_across: pixels(s!("blur_across"))?,
            blur_down: pixels(s!("blur_down"))?,
            samplers: [
                [sampler(false, false)?, sampler(false, true)?],
                [sampler(true, false)?, sampler(true, true)?],
            ],
            opacity: card.blend(Blend::Opacity)?,
            add: card.blend(Blend::Add)?,
            rasterizer: card.rasterizer()?,
            warp_count: warp_triangles.len() as u32,
            warp_triangles: card.buffer(D3D11_BIND_INDEX_BUFFER, &warp_triangles)?,
            composite_count: composite_triangles.len() as u32,
            composite_triangles: card.buffer(D3D11_BIND_INDEX_BUFFER, &composite_triangles)?,
            vertices: Stream::new(D3D11_BIND_VERTEX_BUFFER),
            sources: Stream::new(D3D11_BIND_VERTEX_BUFFER),
            split: Vec::new(),
            vertex_numbers: Stream::new(D3D11_BIND_CONSTANT_BUFFER),
            pixel_numbers: Stream::new(D3D11_BIND_CONSTANT_BUFFER),
        })
    }

    fn sampler(&self, wraps: bool, is_smooth: bool) -> Option<ID3D11SamplerState> {
        self.samplers[usize::from(wraps)][usize::from(is_smooth)].clone()
    }
}

/// All that is needed to draw one picture.
struct Work<'a> {
    card: &'a Card,
    tools: &'a mut Tools,
    canvases: &'a mut Canvases,
    show: &'a mut Show,
    heard: &'a mut Listener,
}

impl Work<'_> {
    /// Makes the next picture from the last.
    fn advance(&mut self, sound: &Sound, clock: &mut Clock) -> Result<()> {
        // First, for the time to be above 0: many presets divide by it.
        clock.step();
        let frame = clock.frame(self.canvases.size);
        let needs_spectrum = self.show.scene.needs_spectrum();
        self.heard
            .hear(sound, frame.count, frame.fps, needs_spectrum);
        self.show.scene.advance(&frame, self.heard);
        self.sketch(true)?;
        self.warp(&frame)?;
        self.blur()?;
        self.sketch(false)?;
        std::mem::swap(&mut self.canvases.last, &mut self.canvases.next);
        self.canvases.is_drawn = true;
        Ok(())
    }

    fn numbers(&self) -> &Numbers {
        &self.show.scene.numbers
    }

    fn warp(&mut self, frame: &Frame) -> Result<()> {
        let Self {
            card,
            tools,
            canvases,
            show,
            heard,
        } = self;
        card.aim(&canvases.next.target, canvases.size);
        card.set_blend(None);
        match &mut show.warp {
            Some(program) => {
                program.set(card, canvases, &mut show.scene, frame, heard)?;
                program.release();
            }
            None => {
                let decay = [show.scene.decay(); 4];
                card.write(&mut tools.pixel_numbers, &[decay])?;
                card.set_pixel_shader(&tools.plain_warp);
                card.set_pixel_numbers(&tools.pixel_numbers);
                card.set_pictures(std::slice::from_ref(&canvases.last.picture));
                let wraps = show.scene.numbers.is_on(Number::Wrap);
                card.set_samplers(&[tools.sampler(wraps, true)]);
            }
        }
        mesh::split(&show.scene.sources, &mut tools.split);
        card.write(&mut tools.sources, &tools.split)?;
        card.set_vertex_shader(&tools.warp, Some(&tools.warp_layout));
        card.set_vertex_numbers(&canvases.grid.half);
        card.set_vertices::<Point>(0, &canvases.grid.warp);
        card.set_vertices::<[f32; 2]>(1, &tools.sources.buffer);
        card.set_triangles(&tools.warp_triangles);
        card.draw_triangles(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, tools.warp_count);
        Ok(())
    }

    /// Makes the blurred copies of the last picture.
    fn blur(&mut self) -> Result<()> {
        let (card, canvases) = (self.card, &*self.canvases);
        if canvases.blurred.is_empty() {
            return Ok(());
        }
        let range = self.show.scene.blur_range();
        let edge_darken = self.numbers().get(Number::Blur1EdgeDarken);
        card.set_blend(None);
        card.set_vertex_shader(&self.tools.full, None);
        let mut from = &canvases.last;
        for (pass, to) in canvases.blurred.iter().enumerate() {
            let numbers = blur::constants(pass, &range, edge_darken, from.size, to.size);
            card.write(&mut self.tools.pixel_numbers, &numbers)?;
            card.aim(&to.target, to.size);
            card.set_pixel_numbers(&self.tools.pixel_numbers);
            card.set_pixel_shader(if pass % 2 == 0 {
                &self.tools.blur_across
            } else {
                &self.tools.blur_down
            });
            card.set_pictures(std::slice::from_ref(&from.picture));
            card.set_samplers(&[self.tools.sampler(false, true)]);
            card.draw(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, 0, 3);
            from = to;
        }
        Ok(())
    }

    /// What samples beyond the edges, where the preset does not say. `MilkDrop` leaves that as it
    /// was for the last thing that was drawn before.
    fn wraps(&self) -> bool {
        self.canvases.blurred.is_empty()
            && (self.show.warp.is_some() || self.numbers().is_on(Number::Wrap))
    }

    /// Draws what goes under the next picture, on the last, or what goes over it.
    fn sketch(&mut self, is_under: bool) -> Result<()> {
        let wraps = self.wraps();
        let (card, canvases, scene) = (self.card, &*self.canvases, &self.show.scene);
        let (sketch, target) = if is_under {
            (&scene.under, &canvases.last)
        } else {
            (&scene.over, &canvases.next)
        };
        if sketch.draws.is_empty() {
            return Ok(());
        }
        let tools = &mut *self.tools;
        card.write(&mut tools.vertices, &sketch.vertices)?;
        card.aim(&target.target, target.size);
        card.set_vertex_shader(&tools.mark, Some(&tools.mark_layout));
        card.set_vertex_numbers(&canvases.grid.half);
        card.set_vertices::<Vertex>(0, &tools.vertices.buffer);
        card.set_samplers(&[tools.sampler(wraps, true)]);
        if !is_under {
            card.set_pictures(std::slice::from_ref(&canvases.last.picture));
        }
        // What was set by the draw before. Most of them are alike.
        let mut set = None;
        for draw in &sketch.draws {
            let wanted = (draw.is_additive, draw.is_textured);
            if set != Some(wanted) {
                card.set_blend(Some(if draw.is_additive {
                    &tools.add
                } else {
                    &tools.opacity
                }));
                card.set_pixel_shader(if draw.is_textured {
                    &tools.mark_picture
                } else {
                    &tools.mark_colour
                });
                set = Some(wanted);
            }
            let join = match draw.join {
                Join::Points => D3D_PRIMITIVE_TOPOLOGY_POINTLIST,
                Join::Lines => D3D_PRIMITIVE_TOPOLOGY_LINELIST,
                Join::Path => D3D_PRIMITIVE_TOPOLOGY_LINESTRIP,
                Join::Triangles => D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
            };
            card.draw(join, draw.first, draw.count);
        }
        Ok(())
    }

    /// Shows the picture.
    fn present(
        &mut self,
        clock: &Clock,
        target: &ID3D11RenderTargetView,
        size: [u32; 2],
    ) -> Result<()> {
        let wraps = self.wraps();
        let Self {
            card,
            tools,
            canvases,
            show,
            heard,
        } = self;
        card.aim(target, size);
        card.set_blend(None);
        let corners = show.scene.corners(show.composite.is_some());
        card.write(&mut tools.vertex_numbers, &corners)?;
        match &mut show.composite {
            Some(program) => {
                let frame = clock.frame(canvases.size);
                // Shaders are shown the picture before, as in `MilkDrop`, which has blurred
                // copies of that one only.
                std::mem::swap(&mut canvases.last, &mut canvases.next);
                let set = program.set(card, canvases, &mut show.scene, &frame, heard);
                std::mem::swap(&mut canvases.last, &mut canvases.next);
                program.release();
                set?;
            }
            None => {
                let finish = show.scene.finish();
                let numbers = [
                    [finish.light[0], finish.light[1], 0.0, 0.0],
                    [finish.echo[0], finish.echo[1], 0.0, 0.0],
                    finish.filters,
                ];
                card.write(&mut tools.pixel_numbers, &numbers)?;
                card.set_pixel_shader(&tools.plain_composite);
                card.set_pixel_numbers(&tools.pixel_numbers);
                card.set_pictures(std::slice::from_ref(&canvases.last.picture));
                card.set_samplers(&[tools.sampler(wraps, true)]);
            }
        }
        card.set_vertex_shader(&tools.composite, Some(&tools.composite_layout));
        card.set_vertex_numbers(&tools.vertex_numbers.buffer);
        card.set_vertices::<Point>(0, &canvases.grid.composite);
        card.set_triangles(&tools.composite_triangles);
        card.draw_triangles(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, tools.composite_count);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::Foundation::HMODULE;
    use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
    use windows::Win32::Graphics::Direct3D11::*;

    struct Screen {
        renderer: Renderer,
        card: Card,
        sound: Sound,
    }

    impl Screen {
        /// Without a graphics card, which not every computer that runs tests has.
        fn new() -> Self {
            let mut device = None;
            // SAFETY: What is written to lives until the call is over.
            unsafe {
                D3D11CreateDevice(
                    None,
                    D3D_DRIVER_TYPE_WARP,
                    HMODULE::default(),
                    D3D11_CREATE_DEVICE_FLAG::default(),
                    None,
                    D3D11_SDK_VERSION,
                    Some(&mut device),
                    None,
                    None,
                )
                .expect("a device");
            }
            let device = device.expect("a device");
            let mut sound = Sound::default();
            for channel in &mut sound.waveform {
                for (n, sample) in channel.iter_mut().enumerate() {
                    *sample = (n as f32 * 0.1).sin() * 0.5;
                }
            }
            Self {
                renderer: Renderer::new(&device).expect("a renderer"),
                card: Card::new(&device).expect("a card"),
                sound,
            }
        }

        /// The colours after some pictures of this size.
        fn draw(&mut self, size: [u32; 2]) -> Vec<[u8; 4]> {
            let canvas = self.card.canvas(size).expect("a canvas");
            for _ in 0..4 {
                let (renderer, sound) = (&mut self.renderer, &self.sound);
                let [width, height] = size;
                renderer
                    .draw(sound, 1.0 / 60.0, &canvas.target, width, height)
                    .expect("a picture");
            }
            self.card.colours(&canvas).expect("its colours")
        }

        fn load(&mut self, preset: &str) {
            self.renderer.load(Preset::read(preset));
        }
    }

    const SIZE: [u32; 2] = [160, 90];

    fn is_all(colours: &[[u8; 4]], colour: [u8; 4]) -> bool {
        colours.iter().all(|is| {
            let mut parts = is.iter().zip(colour);
            parts.all(|(is, should)| is.abs_diff(should) < 3)
        })
    }

    #[test]
    fn waves_are_seen() {
        let mut screen = Screen::new();
        assert!(is_all(&screen.draw(SIZE), [0, 0, 0, 255]));
        screen.load("nWaveMode=0\nwave_r=1\nwave_g=0\nwave_b=0\nfWaveAlpha=1");
        let colours = screen.draw(SIZE);
        assert!(colours.iter().any(|[red, ..]| *red > 200));
        assert!(colours.iter().all(|[_, green, blue, _]| green | blue == 0));
        // Pictures of other sizes start with what was there.
        for size in [[1, 1], [90, 160], [300, 20]] {
            assert_eq!(screen.draw(size).len(), (size[0] * size[1]) as usize);
        }
    }

    #[test]
    fn there_is_something_to_change() {
        let mut screen = Screen::new();
        // It draws nothing of its own.
        let only_changes = "fWaveAlpha=0\nfDecay=1";
        screen.load(only_changes);
        assert!(is_all(&screen.draw(SIZE), [0, 0, 0, 255]));
        let mut screen = Screen::new();
        screen.load(only_changes);
        let canvas = screen.card.canvas(SIZE).expect("a canvas");
        let [width, height] = SIZE;
        let warmed = screen.renderer.warm_up(&canvas.target, width, height);
        warmed.expect("a picture");
        assert_eq!(screen.renderer.clock.count, 0);
        assert!(screen.draw(SIZE).iter().any(|[red, ..]| *red > 100));
    }

    #[test]
    fn shaders_get_their_numbers() {
        let mut screen = Screen::new();
        screen.load(
            "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nfWaveAlpha=0\n\
             per_frame_1=q5=0.5;\n\
             warp_1=`shader_body { ret = float3(q5, 0, 0.25); }\n\
             comp_1=`float own = 0.25;\n\
             comp_2=`shader_body {\n\
             comp_3=`ret = GetPixel(uv) + float3(0, texsize.x / 640, 0) + GetBlur1(uv)*own;\n\
             comp_4=`}",
        );
        assert_eq!(screen.renderer.problems(), [""; 0]);
        let colours = screen.draw(SIZE);
        let middle = colours[45 * 160 + 80];
        assert!(is_all(&[middle], [159, 64, 80, 255]), "{middle:?}");
    }

    #[test]
    fn broken_shaders_are_replaced() {
        let mut screen = Screen::new();
        screen.load(
            "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nwave_a=1\n\
             warp_1=`shader_body { ret = nothing; }\n\
             comp_1=`shader_body { ret = tex2D(sampler_main, uv).xyz + 0.2; }",
        );
        let problems = screen.renderer.problems();
        assert_eq!(problems.len(), 1);
        assert!(problems[0].contains("nothing"), "{problems:?}");
        assert!(screen.draw(SIZE).iter().all(|[red, ..]| *red >= 50));
    }

    #[test]
    fn there_are_sixty_pictures_a_second_at_most() {
        for (screen, pictures) in [(144.0, 59..=61), (60.0, 59..=60), (24.0, 24..=24)] {
            let mut clock = Clock::default();
            let count = (0..screen as u32)
                .filter(|_| {
                    let is_time = clock.wait(1.0 / screen);
                    if is_time {
                        clock.step();
                    }
                    is_time
                })
                .count();
            assert!(pictures.contains(&count), "{count} at {screen}");
            assert!((0.95..=1.01).contains(&clock.seconds), "{}", clock.seconds);
        }
    }

    #[test]
    fn large_targets_get_smaller_canvases() {
        assert_eq!(canvas_size([1920, 1080]), [1920, 1080]);
        assert_eq!(canvas_size([3840, 2160]), [2560, 1440]);
        assert_eq!(canvas_size([1, 100_000]), [1, 2560]);
    }
}
