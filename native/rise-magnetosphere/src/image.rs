//! Puts Apple's component in memory. This knows the one build of iTunes 12.6.5 for Intel, and
//! refuses any other. None of what macOS would start by itself is run.

use std::ffi::{c_void, CStr};

use sha2::{Digest, Sha256};
use windows::Win32::System::Memory::{
    VirtualAlloc, VirtualFree, VirtualProtect, MEM_COMMIT, MEM_RELEASE, MEM_RESERVE,
    PAGE_EXECUTE_READ, PAGE_PROTECTION_FLAGS, PAGE_READONLY, PAGE_READWRITE,
};

use crate::{gl, mac};

const DIGEST: &str = "e720694615a4d684c19bb424e7f8ad8ce07254333e72b8dc37104dc6deb918e0";
/// Where the component expects to be.
const HOME: usize = 0x1_0000_0000;
const CODE_END: usize = 0x6_3000;
const DATA: usize = 0x13_7000;
const END: usize = 0x14_9000;
const MOVES: std::ops::Range<usize> = END..END + 2392;
const MOVED: usize = 6691;
const IMPORTS: std::ops::Range<usize> = 1_372_424..1_372_424 + 7928;
const STACK_GUARD: usize = 0x13_77E0;
/// What stands in for a function that is not there: it says which one was missed, and stops.
const MISSING_SIZE: usize = 32;
const MISSING_ROOM: usize = 1 << 14;

pub struct Image {
    base: *mut u8,
    missing: *mut u8,
    missing_count: usize,
    names: Vec<std::ffi::CString>,
    guard: Box<u64>,
}

impl Image {
    pub fn load(file: &[u8]) -> Result<Self, String> {
        if format!("{:x}", Sha256::digest(file)) != DIGEST {
            return Err("This is not the VisualizerService of iTunes 12.6.5 for Intel.".into());
        }
        if !std::is_x86_feature_detected!("sse4.1") {
            return Err("Magnetosphere needs a processor with SSE4.1.".into());
        }
        let mut image = Self {
            base: reserve(END)?,
            missing: std::ptr::null_mut(),
            missing_count: 0,
            names: Vec::new(),
            guard: Box::new(0x5269_7365_4D61_6700),
        };
        image.missing = reserve(MISSING_ROOM)?;
        // SAFETY: the file is longer than this, as its digest shows, and so is the memory.
        unsafe { image.base.copy_from_nonoverlapping(file.as_ptr(), END) };
        image.fix_addresses(&file[MOVES])?;
        image.import(&file[IMPORTS])?;
        // SAFETY: each of these ranges is in memory that is this image's.
        unsafe {
            protect(image.base, CODE_END, PAGE_EXECUTE_READ)?;
            protect(image.base.add(CODE_END), DATA - CODE_END, PAGE_READONLY)?;
            protect(image.missing, MISSING_ROOM, PAGE_EXECUTE_READ)?;
        }
        Ok(image)
    }

    pub fn function(&self, offset: usize) -> *const () {
        assert!((0x1720..0x6_1F10).contains(&offset));
        self.base.wrapping_add(offset).cast()
    }

    fn slot(&mut self, offset: usize) -> &mut usize {
        assert!((DATA..END).contains(&offset) && offset % 8 == 0);
        // SAFETY: a whole word in the part of the image that can be written.
        unsafe { &mut *self.base.add(offset).cast() }
    }

    /// Everything that points into the image is told where the image is.
    fn fix_addresses(&mut self, table: &[u8]) -> Result<(), String> {
        let mut table = table
            .strip_prefix(&[0x11, 0x22])
            .ok_or("The table of addresses is not as expected.")?;
        let base = self.base as usize;
        let mut offset = DATA + number(&mut table);
        let mut moved = 0;
        while let Some((&step, rest)) = table.split_first() {
            table = rest;
            let small = usize::from(step & 15);
            let (count, skip) = match step >> 4 {
                0 => break,
                3 => (0, number(&mut table)),
                4 => (0, small * 8),
                5 => (small, 0),
                6 => (number(&mut table), 0),
                7 => (1, number(&mut table)),
                8 => (number(&mut table), number(&mut table)),
                _ => return Err("The table of addresses is not as expected.".into()),
            };
            if count == 0 {
                offset += skip;
            }
            for _ in 0..count {
                let slot = self.slot(offset);
                *slot = *slot - HOME + base;
                offset += 8 + skip;
                moved += 1;
            }
        }
        if moved == MOVED {
            Ok(())
        } else {
            Err("The table of addresses is not whole.".into())
        }
    }

    fn import(&mut self, mut table: &[u8]) -> Result<(), String> {
        while table.first() == Some(&0x72) {
            table = &table[1..];
            let offset = DATA + number(&mut table);
            let start = if table[0] == 0x20 { 4 } else { 3 };
            let name = CStr::from_bytes_until_nul(&table[start..]).map_err(|e| e.to_string())?;
            table = &table[start + name.count_bytes() + 3..];
            let plain = name.to_string_lossy();
            let found = gl::find(plain.trim_end_matches("APPLE")).or_else(|| mac::find(&plain));
            let address = match found {
                Some(address) => address,
                None => self.stand_in(name),
            };
            *self.slot(offset) = address;
        }
        for (offset, address) in mac::constants() {
            *self.slot(offset) = address;
        }
        *self.slot(STACK_GUARD) = std::ptr::from_ref(&*self.guard) as usize;
        Ok(())
    }

    fn stand_in(&mut self, name: &CStr) -> usize {
        let name = name.to_owned();
        let at = self.missing_count * MISSING_SIZE;
        assert!(at + MISSING_SIZE <= MISSING_ROOM);
        // mov rdi, name; mov rax, missing; jmp rax
        let mut code = vec![0x48, 0xBF];
        code.extend((name.as_ptr() as usize).to_le_bytes());
        code.extend([0x48, 0xB8]);
        code.extend((mac::missing as *const () as usize).to_le_bytes());
        code.extend([0xFF, 0xE0]);
        self.names.push(name);
        self.missing_count += 1;
        // SAFETY: there is room, and nothing runs in there yet.
        unsafe {
            let to = self.missing.add(at);
            to.copy_from_nonoverlapping(code.as_ptr(), code.len());
            to as usize
        }
    }
}

impl Drop for Image {
    fn drop(&mut self) {
        for memory in [self.base, self.missing] {
            if !memory.is_null() {
                // SAFETY: it came from `reserve`, and the engine that ran in it is gone.
                let _ = unsafe { VirtualFree(memory.cast(), 0, MEM_RELEASE) };
            }
        }
    }
}

fn reserve(size: usize) -> Result<*mut u8, String> {
    // SAFETY: this asks for new memory.
    let memory = unsafe { VirtualAlloc(None, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE) };
    if memory.is_null() {
        Err("There is no memory for Magnetosphere.".into())
    } else {
        Ok(memory.cast())
    }
}

/// # Safety
/// The memory has to come from `reserve`, with nothing using it in a way that is being ruled out.
unsafe fn protect(from: *mut u8, size: usize, to: PAGE_PROTECTION_FLAGS) -> Result<(), String> {
    let mut before = PAGE_PROTECTION_FLAGS::default();
    // SAFETY: as the caller has promised.
    unsafe { VirtualProtect(from.cast::<c_void>(), size, to, &mut before) }
        .map_err(|error| error.message())
}

/// A number of seven bits a byte.
fn number(bytes: &mut &[u8]) -> usize {
    let mut value = 0;
    for shift in (0..64).step_by(7) {
        let Some((&part, rest)) = bytes.split_first() else {
            break;
        };
        *bytes = rest;
        value |= usize::from(part & 127) << shift;
        if part < 128 {
            break;
        }
    }
    value
}
