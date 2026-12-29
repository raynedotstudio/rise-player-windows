//! The little of macOS that the engine uses. All of it runs on the thread that draws.

use std::cell::{Cell, RefCell};
use std::ffi::{c_char, c_void, CStr};

extern "C" {
    fn _aligned_malloc(size: usize, alignment: usize) -> *mut c_void;
    fn _aligned_free(memory: *mut c_void);
}

#[derive(Clone, Copy)]
#[repr(C, align(16))]
struct Matrix([f32; 16]);

const IDENTITY: Matrix = Matrix([
    1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0,
]);
static STILL: Matrix = IDENTITY;
static NOTHING: Matrix = Matrix([0.0; 16]);

impl Matrix {
    /// Column by column, as OpenGL has them.
    fn times(&self, other: &Self) -> Self {
        Self(std::array::from_fn(|n| {
            let (column, row) = (n / 4, n % 4);
            (0..4)
                .map(|k| self.0[k * 4 + row] * other.0[column * 4 + k])
                .sum()
        }))
    }

    /// A turn that takes one axis towards the other.
    fn turn(from: usize, to: usize, radians: f32) -> Self {
        let (sin, cos) = radians.sin_cos();
        let mut matrix = IDENTITY;
        matrix.0[from * 4 + from] = cos;
        matrix.0[from * 4 + to] = sin;
        matrix.0[to * 4 + from] = -sin;
        matrix.0[to * 4 + to] = cos;
        matrix
    }
}

struct Stack(Vec<Matrix>);

impl Stack {
    fn top(&mut self) -> &mut Matrix {
        if self.0.is_empty() {
            self.0.push(IDENTITY);
        }
        let last = self.0.len() - 1;
        &mut self.0[last]
    }

    fn apply(&mut self, matrix: &Matrix) {
        let top = self.top();
        *top = top.times(matrix);
    }
}

thread_local! {
    static TIME: Cell<u64> = const { Cell::new(0) };
    static SEED: Cell<u32> = const { Cell::new(1) };
    // The engine keeps the address of each, so they stay where they are.
    #[allow(clippy::vec_box)]
    static STACKS: RefCell<Vec<Box<Stack>>> = const { RefCell::new(Vec::new()) };
}

pub fn set_time(seconds: f64) {
    TIME.set((seconds * 1e9).round() as u64);
}

pub extern "sysv64" fn srand(seed: u32) {
    SEED.set(seed.max(1));
}

extern "sysv64" fn rand() -> i32 {
    let next = (u64::from(SEED.get()) * 16_807 % 2_147_483_647) as u32;
    SEED.set(next.max(1));
    next as i32
}

extern "sysv64" fn time() -> u64 {
    TIME.get()
}

extern "sysv64" fn time_base(into: &mut [u32; 2]) -> i32 {
    *into = [1, 1];
    0
}

extern "sysv64" fn stack_create(_: *const c_void) -> *mut Stack {
    let mut stack = Box::new(Stack(vec![IDENTITY]));
    let address: *mut Stack = &mut *stack;
    STACKS.with_borrow_mut(|stacks| stacks.push(stack));
    address
}

/// Only stacks are freed. Songs are lent, and stay the program's.
extern "sysv64" fn release(object: *const c_void) {
    STACKS.with_borrow_mut(|stacks| {
        stacks.retain(|stack| !std::ptr::eq(std::ptr::from_ref(&**stack).cast(), object));
    });
}

extern "sysv64" fn stack_get(stack: &mut Stack) -> Matrix {
    *stack.top()
}
extern "sysv64" fn stack_load(stack: &mut Stack, matrix: Matrix) {
    *stack.top() = matrix;
}
extern "sysv64" fn stack_push(stack: &mut Stack) {
    let top = *stack.top();
    stack.0.push(top);
}
extern "sysv64" fn stack_pop(stack: &mut Stack) {
    if stack.0.len() > 1 {
        stack.0.pop();
    }
}
extern "sysv64" fn stack_size(stack: &Stack) -> usize {
    stack.0.len()
}
extern "sysv64" fn rotate_x(stack: &mut Stack, radians: f32) {
    stack.apply(&Matrix::turn(1, 2, radians));
}
extern "sysv64" fn rotate_y(stack: &mut Stack, radians: f32) {
    stack.apply(&Matrix::turn(2, 0, radians));
}
extern "sysv64" fn rotate_z(stack: &mut Stack, radians: f32) {
    stack.apply(&Matrix::turn(0, 1, radians));
}
extern "sysv64" fn scale(stack: &mut Stack, x: f32, y: f32, z: f32) {
    let mut matrix = IDENTITY;
    (matrix.0[0], matrix.0[5], matrix.0[10]) = (x, y, z);
    stack.apply(&matrix);
}
extern "sysv64" fn translate(stack: &mut Stack, x: f32, y: f32, z: f32) {
    let mut matrix = IDENTITY;
    (matrix.0[12], matrix.0[13], matrix.0[14]) = (x, y, z);
    stack.apply(&matrix);
}

#[repr(C)]
struct Pair(f32, f32);
extern "sysv64" fn sincos(x: f32) -> Pair {
    Pair(x.sin(), x.cos())
}

macro_rules! sums {
    ($($name:ident($($x:ident),+: $t:ty) = $sum:expr;)*) => {
        $(extern "sysv64" fn $name($($x: $t),+) -> $t { $sum })*
    };
}
sums! {
    acosf(x: f32) = x.acos();
    asinf(x: f32) = x.asin();
    atanf(x: f32) = x.atan();
    atan2f(y, x: f32) = y.atan2(x);
    cosf(x: f32) = x.cos();
    sinf(x: f32) = x.sin();
    tanf(x: f32) = x.tan();
    exp2f(x: f32) = x.exp2();
    logf(x: f32) = x.ln();
    powf(x, y: f32) = x.powf(y);
    roundf(x: f32) = x.round();
    exp(x: f64) = x.exp();
    fmod(x, y: f64) = x % y;
    hypot(x, y: f64) = x.hypot(y);
    log2(x: f64) = x.log2();
    round(x: f64) = x.round();
    sin(x: f64) = x.sin();
    tan(x: f64) = x.tan();
}

extern "sysv64" fn allocate(size: usize) -> *mut c_void {
    // SAFETY: any size is fine, and 16 is a power of two.
    let memory = unsafe { _aligned_malloc(size.max(1), 16) };
    if memory.is_null() {
        std::process::abort();
    }
    memory
}
extern "sysv64" fn allocate_clear(count: usize, size: usize) -> *mut c_void {
    let Some(size) = count.checked_mul(size) else {
        std::process::abort()
    };
    let memory = allocate(size);
    // SAFETY: that much was just allocated.
    unsafe { memory.cast::<u8>().write_bytes(0, size) };
    memory
}
extern "sysv64" fn allocate_aligned(into: &mut *mut c_void, alignment: usize, size: usize) -> i32 {
    const NO_MEMORY: i32 = 12;
    // SAFETY: the engine asks for powers of two.
    *into = unsafe { _aligned_malloc(size.max(1), alignment.max(16)) };
    if into.is_null() {
        NO_MEMORY
    } else {
        0
    }
}
unsafe extern "sysv64" fn free(memory: *mut c_void) {
    // SAFETY: all memory the engine frees came from the functions above.
    unsafe { _aligned_free(memory) };
}

unsafe extern "sysv64" fn memcpy(to: *mut u8, from: *const u8, size: usize) -> *mut u8 {
    // SAFETY: the engine's own pointers. This also allows for ranges that overlap.
    unsafe { to.copy_from(from, size) };
    to
}
unsafe extern "sysv64" fn memset(to: *mut u8, value: i32, size: usize) -> *mut u8 {
    // SAFETY: as above.
    unsafe { to.write_bytes(value as u8, size) };
    to
}
unsafe extern "sysv64" fn bzero(to: *mut u8, size: usize) {
    // SAFETY: as above.
    unsafe { to.write_bytes(0, size) };
}
unsafe extern "sysv64" fn memcmp(a: *const u8, b: *const u8, size: usize) -> i32 {
    // SAFETY: as above.
    let (a, b) = unsafe {
        (
            std::slice::from_raw_parts(a, size),
            std::slice::from_raw_parts(b, size),
        )
    };
    a.cmp(b) as i32
}
unsafe extern "sysv64" fn strlen(text: *const c_char) -> usize {
    // SAFETY: the engine's texts end in a zero.
    unsafe { CStr::from_ptr(text) }.count_bytes()
}
unsafe extern "sysv64" fn strcmp(a: *const c_char, b: *const c_char) -> i32 {
    // SAFETY: as above.
    unsafe { CStr::from_ptr(a).cmp(CStr::from_ptr(b)) as i32 }
}
unsafe extern "sysv64" fn strncmp(a: *const u8, b: *const u8, most: usize) -> i32 {
    for n in 0..most {
        // SAFETY: neither is read beyond its end.
        let (a, b) = unsafe { (*a.add(n), *b.add(n)) };
        if a != b || a == 0 {
            return i32::from(a) - i32::from(b);
        }
    }
    0
}
/// Says what the engine has to say, such as why a shader is wrong. What would be filled in is not.
unsafe extern "sysv64" fn say(text: *const c_char) -> i32 {
    // SAFETY: as above.
    eprintln!("{}", unsafe { CStr::from_ptr(text) }.to_string_lossy());
    0
}

/// A text of Apple's C++ library: short ones are inside of it, long ones elsewhere.
#[repr(C)]
struct Text([u8; 24]);

impl Text {
    const SHORT: usize = 22;

    fn words(&self) -> [usize; 3] {
        // SAFETY: both are 24 bytes that can be anything.
        unsafe {
            std::ptr::from_ref(self)
                .cast::<[usize; 3]>()
                .read_unaligned()
        }
    }

    /// # Safety
    /// As many bytes have to be there. What the text was before is forgotten.
    unsafe fn put(&mut self, from: *const u8, size: usize) {
        self.0 = [0; 24];
        let to = if size <= Self::SHORT {
            self.0[0] = (size as u8) << 1;
            self.0[1..].as_mut_ptr()
        } else {
            let room = (size + 16) & !15;
            let memory: *mut u8 = allocate(room).cast();
            let words = [room | 1, size, memory as usize];
            // SAFETY: as in `words`.
            unsafe {
                std::ptr::from_mut(self)
                    .cast::<[usize; 3]>()
                    .write_unaligned(words);
            };
            memory
        };
        // SAFETY: there is room for them and for the zero after.
        unsafe {
            to.copy_from_nonoverlapping(from, size);
            to.add(size).write(0);
        }
    }

    fn long(&self) -> Option<(*mut u8, usize)> {
        let [_, size, memory] = self.words();
        (self.0[0] & 1 == 1).then_some((memory as *mut u8, size))
    }
}

unsafe extern "sysv64" fn text_init(text: &mut Text, from: *const u8, size: usize) {
    // SAFETY: as the C++ library asks.
    unsafe { text.put(from, size) };
}
unsafe extern "sysv64" fn text_copy(text: &mut Text, other: &Text) {
    let (from, size) = match other.long() {
        Some((memory, size)) => (memory.cast_const(), size),
        None => (other.0[1..].as_ptr(), usize::from(other.0[0] >> 1)),
    };
    // SAFETY: the other text is whole.
    unsafe { text.put(from, size) };
}
unsafe extern "sysv64" fn text_drop(text: &mut Text) {
    if let Some((memory, _)) = text.long() {
        // SAFETY: a long text has memory of its own.
        unsafe { free(memory.cast()) };
    }
}
unsafe extern "sysv64" fn text_assign(text: &mut Text, from: *const c_char) -> *mut Text {
    let before = Text(text.0);
    // SAFETY: the new text can be part of the old one, so that goes last.
    unsafe {
        text.put(from.cast(), strlen(from));
        let mut before = before;
        text_drop(&mut before);
    }
    text
}

/// Something is only made once. There is one thread, so nobody has to wait.
extern "sysv64" fn guard_acquire(guard: &mut u8) -> i32 {
    i32::from(*guard == 0)
}
extern "sysv64" fn guard_release(guard: &mut u8) {
    *guard = 1;
}

unsafe extern "sysv64" fn system_value(
    name: *const c_char,
    into: &mut i32,
    size: &mut usize,
    _: *const c_void,
    _: usize,
) -> i32 {
    // SAFETY: the engine's texts end in a zero.
    if unsafe { CStr::from_ptr(name) } == c"hw.optional.sse3" && *size == 4 {
        *into = 1;
        0
    } else {
        -1
    }
}

extern "sysv64" fn data_length(_: *const c_void) -> usize {
    size_of::<crate::sound::Sound>()
}
extern "sysv64" fn same(object: *const c_void) -> *const c_void {
    object
}
extern "sysv64" fn none() -> usize {
    0
}

/// Work that macOS would share among threads.
#[repr(C)]
struct Block {
    class: *const c_void,
    flags: u32,
    reserved: u32,
    run: unsafe extern "sysv64" fn(*const Block, usize),
}
unsafe extern "sysv64" fn for_each(count: usize, _: *const c_void, block: *const Block) {
    for n in 0..count {
        // SAFETY: the block lives until all of it is done.
        unsafe { ((*block).run)(block, n) };
    }
}

pub unsafe extern "sysv64" fn missing(name: *const c_char) -> ! {
    // SAFETY: the name is the image's, which is running.
    let name = unsafe { CStr::from_ptr(name) }.to_string_lossy();
    eprintln!("Magnetosphere asked for {name}, which is not there.");
    std::process::abort()
}
extern "sysv64" fn overrun() -> ! {
    eprintln!("Magnetosphere wrote past the end of something.");
    std::process::abort()
}

/// What the engine reads or calls without a name: what is nought, what stands still, and how it
/// allocates.
pub fn constants() -> [(usize, usize); 14] {
    let nothing = std::ptr::from_ref(&NOTHING) as usize;
    let still = std::ptr::from_ref(&STILL) as usize;
    let none = none as *const () as usize;
    let free = free as *const () as usize;
    let allocate = allocate as *const () as usize;
    [
        (0x13_7010, nothing),
        (0x13_7018, nothing),
        (0x13_7020, nothing),
        (0x13_7028, nothing),
        (0x13_7030, still),
        (0x13_7830, still),
        (0x13_77F0, nothing),
        (0x13_7878, none),
        (0x13_7888, none),
        (0x13_7890, same as *const () as usize),
        (0x13_7AB8, free),
        (0x13_7AC0, free),
        (0x13_7AC8, allocate),
        (0x13_7AD0, allocate),
    ]
}

macro_rules! names {
    ($wanted:expr, $($name:literal => $function:expr,)*) => {
        match $wanted {
            $($name => Some($function as *const () as usize),)*
            _ => None,
        }
    };
}

pub fn find(name: &str) -> Option<usize> {
    names!(name,
        "GLKMatrixStackCreate" => stack_create,
        "GLKMatrixStackGetMatrix4" => stack_get,
        "GLKMatrixStackLoadMatrix4" => stack_load,
        "GLKMatrixStackPush" => stack_push,
        "GLKMatrixStackPop" => stack_pop,
        "GLKMatrixStackSize" => stack_size,
        "GLKMatrixStackRotateX" => rotate_x,
        "GLKMatrixStackRotateY" => rotate_y,
        "GLKMatrixStackRotateZ" => rotate_z,
        "GLKMatrixStackScale" => scale,
        "GLKMatrixStackTranslate" => translate,
        "_ZNSt3__112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEE6__initEPKcm" => text_init,
        "_ZNSt3__112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEE6assignEPKc" => text_assign,
        "_ZNSt3__112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEEC1ERKS5_" => text_copy,
        "_ZNSt3__112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEED1Ev" => text_drop,
        "__cxa_guard_acquire" => guard_acquire,
        "__cxa_guard_release" => guard_release,
        "__stack_chk_fail" => overrun,
        "__sincosf_stret" => sincos,
        "acosf" => acosf,
        "asinf" => asinf,
        "atan2f" => atan2f,
        "atanf" => atanf,
        "cosf" => cosf,
        "exp" => exp,
        "exp2f" => exp2f,
        "fmod" => fmod,
        "hypot" => hypot,
        "log2" => log2,
        "logf" => logf,
        "powf" => powf,
        "round" => round,
        "roundf" => roundf,
        "sin" => sin,
        "sinf" => sinf,
        "tan" => tan,
        "tanf" => tanf,
        "malloc" => allocate,
        "calloc" => allocate_clear,
        "posix_memalign" => allocate_aligned,
        "free" => free,
        "memcpy" => memcpy,
        "memset" => memset,
        "memcmp" => memcmp,
        "bzero" => bzero,
        "__bzero" => bzero,
        "strlen" => strlen,
        "strcmp" => strcmp,
        "strncmp" => strncmp,
        "puts" => say,
        "printf" => say,
        "rand" => rand,
        "srand" => srand,
        "mach_absolute_time" => time,
        "mach_timebase_info" => time_base,
        "sysctlbyname" => system_value,
        "CFDataGetBytePtr" => same,
        "CFDataGetLength" => data_length,
        "CFRetain" => same,
        "CFRelease" => release,
        "objc_retainAutoreleasedReturnValue" => same,
        // The pictures that it writes help and song names on. It goes without.
        "CGColorSpaceCreateDeviceRGB" => none,
        "CGBitmapContextCreate" => none,
        "CGColorSpaceRelease" => none,
        "dispatch_get_global_queue" => none,
        "dispatch_apply" => for_each,
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn texts_are_copied_whole() {
        for words in [
            "",
            "short",
            "twenty-two letters it.",
            "a text that is far too long to be kept inside",
        ] {
            let source = std::ffi::CString::new(words).expect("a text");
            let (mut a, mut b) = (Text([0; 24]), Text([0; 24]));
            // SAFETY: the texts are made before they are used, and dropped once.
            unsafe {
                text_assign(&mut a, source.as_ptr());
                text_copy(&mut b, &a);
                text_drop(&mut a);
                let start = b
                    .long()
                    .map_or(b.0[1..].as_ptr(), |(memory, _)| memory.cast_const());
                assert_eq!(CStr::from_ptr(start.cast()).to_str(), Ok(words));
                assert_eq!(b.long().is_some(), words.len() > Text::SHORT);
                text_drop(&mut b);
            }
        }
    }

    #[test]
    fn turns_go_the_way_of_opengl() {
        let mut stack = Stack(vec![IDENTITY]);
        translate(&mut stack, 5.0, 0.0, 0.0);
        rotate_z(&mut stack, std::f32::consts::FRAC_PI_2);
        // What was along x is along y, and what is moved is moved first.
        let top = stack.top().0;
        assert!((top[1] - 1.0).abs() < 1e-6 && top[0].abs() < 1e-6);
        assert_eq!(top[12], 5.0);
    }
}
