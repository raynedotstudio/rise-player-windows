//! Draws presets on any graphics card there is a [`Card`] for.

use crate::adjust::Adjust;
use crate::blur;
use crate::card::{Blend, Canvas, Card, Own, Sight, Wants, SLOTS};
use crate::mesh::{self, Aspect};
use crate::noise;
use crate::preset::{Number, Numbers, Preset};
use crate::random::Random;
use crate::scene::{Frame, Scene};
use crate::shader::{Source, Stage};
use crate::sound::Listener;
use rise_eel::Sound;

/// How wide or high the pictures are at most. Beyond that they are shown larger than they are.
const LONGEST: u32 = 2560;

/// Presets change with every picture, so that they must not get many more than they were made for.
const MOST_PER_SECOND: f64 = 60.0;

/// Draws presets on anything the graphics card can draw on.
///
/// With Direct3D 11, drawing changes, and then clears, all state of the device's immediate context.
#[derive(Debug)]
pub struct Renderer<C: Card> {
    card: C,
    tools: Tools<C>,
    random: Random,
    clock: Clock,
    heard: Listener,
    /// The kinds of noise that were needed so far.
    noise: Vec<(&'static str, C::Picture)>,
    canvases: Option<Canvases<C>>,
    show: Option<Show<C>>,
    adjust: Adjust,
    problems: Vec<String>,
}

impl<C: Card> Renderer<C> {
    /// The renderer must stay on the thread that uses the card.
    pub(crate) fn on(card: C) -> Result<Self, C::Problem> {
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

    /// Has chance fall the same way every time, so that pictures can be compared.
    #[cfg(any(test, feature = "compare"))]
    pub fn seed(&mut self, seed: u64) {
        self.random = Random::new(seed);
    }

    /// Shows this preset from the next picture on. It starts with what is there now, as most
    /// presets look best with something to change.
    pub fn load(&mut self, preset: Preset) {
        self.problems.clear();
        let [warp, composite] = self
            .card
            .preset_shaders([
                (Stage::Warp, preset.warp_shader.as_deref()),
                (Stage::Composite, preset.composite_shader.as_deref()),
            ])
            .map(|(made, problems)| {
                self.problems.extend(problems);
                let (shader, wants) = made?;
                let program = self.program(shader, wants);
                program
                    .map_err(|problem| self.problems.push(problem.to_string()))
                    .ok()
            });
        let levels = |program: &Option<Program<C>>| {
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
        target: &C::Target,
        width: u32,
        height: u32,
    ) -> Result<(), C::Problem> {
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

    #[cfg(test)]
    pub(crate) fn pictures(&self) -> u64 {
        self.clock.count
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
        target: &C::Target,
        width: u32,
        height: u32,
    ) -> Result<(), C::Problem> {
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
    fn program(&mut self, shader: C::Shader, wants: Wants) -> Result<Program<C>, C::Problem> {
        let mut program = Program {
            shader,
            numbers: self.card.numbers()?,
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
            program.samplers[slot] = Some(self.tools.sampler(wraps, is_smooth));
        }
        Ok(program)
    }

    /// The noise with this name, or another one for the pictures presets have but we do not.
    fn noise(&mut self, name: &str, is_cube: bool) -> Result<C::Picture, C::Problem> {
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
struct Show<C: Card> {
    scene: Scene,
    /// None is how `MilkDrop` 1 draws.
    warp: Option<Program<C>>,
    composite: Option<Program<C>>,
    blur_passes: usize,
}

/// A preset's shader, and all it reads.
#[derive(Debug)]
struct Program<C: Card> {
    shader: C::Shader,
    wants: Wants,
    numbers: C::Numbers,
    /// Noise. What changes with every picture is filled in when it is drawn.
    pictures: [Option<C::Picture>; SLOTS],
    samplers: [Option<C::Sampler>; SLOTS],
}

impl<C: Card> Program<C> {
    /// `corners` is what the shader for the points is given.
    fn set(
        &mut self,
        card: &C,
        canvases: &Canvases<C>,
        corners: &C::Numbers,
        scene: &mut Scene,
        frame: &Frame,
        heard: &Listener,
    ) -> Result<(), C::Problem> {
        for picture in &self.wants.pictures {
            let canvas = match picture.source {
                Source::Main => Some(&canvases.last),
                Source::Blur(level) => canvases.blurred.get(level * 2 + 1),
                Source::Named => continue,
            };
            self.pictures[picture.slot] = canvas.map(|canvas| canvas.picture.clone());
        }
        for &(uniform, first) in &self.wants.uniforms {
            if let Some(registers) = self.wants.registers.get_mut(first..) {
                scene.fill(uniform, frame, heard, &canvases.blur_sizes, registers);
            }
        }
        card.write_numbers(&mut self.numbers, &self.wants.registers)?;
        card.look(&Sight {
            shader: &self.shader,
            corners: Some(corners),
            numbers: Some(&self.numbers),
            pictures: &self.pictures,
            samplers: &self.samplers,
        });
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
struct Canvases<C: Card> {
    size: [u32; 2],
    /// Whether there is anything on them.
    is_drawn: bool,
    last: Canvas<C>,
    next: Canvas<C>,
    blurred: Vec<Canvas<C>>,
    blur_sizes: [[u32; 2]; blur::LEVELS * 2],
    grid: Grid<C>,
}

/// The points that everything is drawn between. They depend on the shape of the picture.
#[derive(Debug)]
struct Grid<C: Card> {
    warp: C::Grid,
    composite: C::Grid,
    /// Half a pixel, as the vertex shaders have it.
    half: C::Numbers,
}

impl<C: Card> Canvases<C> {
    fn new(card: &C, size: [u32; 2]) -> Result<Self, C::Problem> {
        let aspect = Aspect::of(size[0] as f32, size[1] as f32);
        let warp = mesh::split_points(&mesh::warp_points(aspect));
        let composite = mesh::composite_points(aspect);
        let [x, y] = size.map(|side| 1.0 / side as f32);
        let mut half = card.numbers()?;
        card.write_numbers(&mut half, &[[x, -y, x * 0.5, y * 0.5]])?;
        Ok(Self {
            size,
            is_drawn: false,
            last: card.canvas(size)?,
            next: card.canvas(size)?,
            blurred: Vec::new(),
            blur_sizes: blur::sizes(size[0], size[1]),
            grid: Grid {
                warp: card.grid(&warp, &mesh::warp_triangles(), true)?,
                composite: card.grid(&composite, &mesh::composite_triangles(), false)?,
                half,
            },
        })
    }

    fn set_blur_passes(&mut self, card: &C, passes: usize) -> Result<(), C::Problem> {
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
fn canvases<'a, C: Card>(
    card: &C,
    tools: &Tools<C>,
    canvases: &'a mut Option<Canvases<C>>,
    target: [u32; 2],
) -> Result<&'a mut Canvases<C>, C::Problem> {
    let size = canvas_size(target);
    let old = canvases.take();
    let current = match old {
        Some(old) if old.size == size => old,
        old => {
            let new = Canvases::new(card, size)?;
            // The next picture is made at once, as only the last is kept.
            if let Some(old) = old {
                card.aim(&new.last.target, size);
                card.set_blend(Blend::None);
                card.look(&Sight {
                    shader: &tools.copy,
                    corners: None,
                    numbers: None,
                    pictures: &[Some(old.last.picture)],
                    samplers: &[Some(tools.sampler(false, true))],
                });
                card.fill();
            }
            new
        }
    };
    Ok(canvases.insert(current))
}

/// What is the same for all presets.
#[derive(Debug)]
struct Tools<C: Card> {
    plain_warp: C::Shader,
    plain_composite: C::Shader,
    mark_colour: C::Shader,
    mark_picture: C::Shader,
    copy: C::Shader,
    blur_across: C::Shader,
    blur_down: C::Shader,
    /// By whether they wrap, and whether they are smooth.
    samplers: [[C::Sampler; 2]; 2],
    marks: C::Marks,
    /// Where each point of the warp grid comes from.
    split: Vec<[f32; 2]>,
    corners: C::Numbers,
    numbers: C::Numbers,
}

impl<C: Card> Tools<C> {
    fn new(card: &C) -> Result<Self, C::Problem> {
        Ok(Self {
            plain_warp: card.own_shader(Own::PlainWarp)?,
            plain_composite: card.own_shader(Own::PlainComposite)?,
            mark_colour: card.own_shader(Own::MarkColour)?,
            mark_picture: card.own_shader(Own::MarkPicture)?,
            copy: card.own_shader(Own::Copy)?,
            blur_across: card.own_shader(Own::BlurAcross)?,
            blur_down: card.own_shader(Own::BlurDown)?,
            samplers: [
                [card.sampler(false, false)?, card.sampler(false, true)?],
                [card.sampler(true, false)?, card.sampler(true, true)?],
            ],
            marks: card.marks()?,
            split: Vec::new(),
            corners: card.numbers()?,
            numbers: card.numbers()?,
        })
    }

    fn sampler(&self, wraps: bool, is_smooth: bool) -> C::Sampler {
        self.samplers[usize::from(wraps)][usize::from(is_smooth)].clone()
    }
}

/// All that is needed to draw one picture.
struct Work<'a, C: Card> {
    card: &'a C,
    tools: &'a mut Tools<C>,
    canvases: &'a mut Canvases<C>,
    show: &'a mut Show<C>,
    heard: &'a mut Listener,
}

impl<C: Card> Work<'_, C> {
    /// Makes the next picture from the last.
    fn advance(&mut self, sound: &Sound, clock: &mut Clock) -> Result<(), C::Problem> {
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

    fn warp(&mut self, frame: &Frame) -> Result<(), C::Problem> {
        let Self {
            card,
            tools,
            canvases,
            show,
            heard,
        } = self;
        mesh::split(&show.scene.sources, &mut tools.split);
        card.write_sources(&mut canvases.grid.warp, &tools.split)?;
        card.aim(&canvases.next.target, canvases.size);
        card.set_blend(Blend::None);
        let half = &canvases.grid.half;
        match &mut show.warp {
            Some(program) => {
                let set = program.set(card, canvases, half, &mut show.scene, frame, heard);
                program.release();
                set?;
            }
            None => {
                let decay = [show.scene.decay(); 4];
                card.write_numbers(&mut tools.numbers, &[decay])?;
                let wraps = show.scene.numbers.is_on(Number::Wrap);
                card.look(&Sight {
                    shader: &tools.plain_warp,
                    corners: Some(half),
                    numbers: Some(&tools.numbers),
                    pictures: &[Some(canvases.last.picture.clone())],
                    samplers: &[Some(tools.sampler(wraps, true))],
                });
            }
        }
        card.draw_grid(&canvases.grid.warp);
        Ok(())
    }

    /// Makes the blurred copies of the last picture.
    fn blur(&mut self) -> Result<(), C::Problem> {
        let (card, canvases) = (self.card, &*self.canvases);
        if canvases.blurred.is_empty() {
            return Ok(());
        }
        let range = self.show.scene.blur_range();
        let edge_darken = self.numbers().get(Number::Blur1EdgeDarken);
        card.set_blend(Blend::None);
        let mut from = &canvases.last;
        for (pass, to) in canvases.blurred.iter().enumerate() {
            let numbers = blur::constants(pass, &range, edge_darken, from.size, to.size);
            card.write_numbers(&mut self.tools.numbers, &numbers)?;
            card.aim(&to.target, to.size);
            card.look(&Sight {
                shader: if pass % 2 == 0 {
                    &self.tools.blur_across
                } else {
                    &self.tools.blur_down
                },
                corners: None,
                numbers: Some(&self.tools.numbers),
                pictures: &[Some(from.picture.clone())],
                samplers: &[Some(self.tools.sampler(false, true))],
            });
            card.fill();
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
    fn sketch(&mut self, is_under: bool) -> Result<(), C::Problem> {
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
        card.write_marks(&mut tools.marks, &sketch.vertices)?;
        card.aim(&target.target, target.size);
        // What is drawn on cannot be read as well.
        let picture = (!is_under).then(|| canvases.last.picture.clone());
        let sampler = Some(tools.sampler(wraps, true));
        // What was set by the draw before. Most of them are alike.
        let mut set = None;
        for draw in &sketch.draws {
            let wanted = (draw.is_additive, draw.is_textured);
            if set != Some(wanted) {
                card.set_blend(if draw.is_additive {
                    Blend::Add
                } else {
                    Blend::Opacity
                });
                card.look(&Sight {
                    shader: if draw.is_textured {
                        &tools.mark_picture
                    } else {
                        &tools.mark_colour
                    },
                    corners: Some(&canvases.grid.half),
                    numbers: None,
                    pictures: std::slice::from_ref(&picture),
                    samplers: std::slice::from_ref(&sampler),
                });
                set = Some(wanted);
            }
            card.draw_marks(&tools.marks, draw.join, draw.first, draw.count);
        }
        Ok(())
    }

    /// Shows the picture.
    fn present(
        &mut self,
        clock: &Clock,
        target: &C::Target,
        size: [u32; 2],
    ) -> Result<(), C::Problem> {
        let wraps = self.wraps();
        let Self {
            card,
            tools,
            canvases,
            show,
            heard,
        } = self;
        card.aim(target, size);
        card.set_blend(Blend::None);
        let corners = show.scene.corners(show.composite.is_some());
        card.write_numbers(&mut tools.corners, &corners)?;
        match &mut show.composite {
            Some(program) => {
                let frame = clock.frame(canvases.size);
                // Shaders are shown the picture before, as in `MilkDrop`, which has blurred
                // copies of that one only.
                std::mem::swap(&mut canvases.last, &mut canvases.next);
                let corners = &tools.corners;
                let set = program.set(card, canvases, corners, &mut show.scene, &frame, heard);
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
                card.write_numbers(&mut tools.numbers, &numbers)?;
                card.look(&Sight {
                    shader: &tools.plain_composite,
                    corners: Some(&tools.corners),
                    numbers: Some(&tools.numbers),
                    pictures: &[Some(canvases.last.picture.clone())],
                    samplers: &[Some(tools.sampler(wraps, true))],
                });
            }
        }
        card.draw_grid(&canvases.grid.composite);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
