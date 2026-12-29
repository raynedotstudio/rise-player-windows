//! A heap for the core alone.
//!
//! Windows' own heap is shared with the whole program, where the interface keeps hundreds of
//! thousands of small objects. What a web page or a list of songs is read into is let go of again
//! at once, but with those objects in between, the memory it took could not be given back.

use std::alloc::{GlobalAlloc, Layout};
use std::ptr;
use std::sync::atomic::{AtomicPtr, Ordering};

use windows::Win32::Foundation::HANDLE;
use windows::Win32::System::Memory::{
    HeapAlloc, HeapCreate, HeapDestroy, HeapFree, HeapReAlloc, HEAP_FLAGS, HEAP_ZERO_MEMORY,
};

/// What every block is aligned to without being asked.
const ALIGNED: usize = 2 * size_of::<usize>();

pub struct OwnHeap(AtomicPtr<core::ffi::c_void>);

impl OwnHeap {
    pub const fn new() -> Self {
        Self(AtomicPtr::new(ptr::null_mut()))
    }

    fn handle(&self) -> Option<HANDLE> {
        let known = self.0.load(Ordering::Acquire);
        if !known.is_null() {
            return Some(HANDLE(known));
        }
        // SAFETY: Makes a heap that grows and that any thread can use.
        let made = unsafe { HeapCreate(HEAP_FLAGS(0), 0, 0) }.ok()?;
        let first = (ptr::null_mut(), made.0);
        match (self.0).compare_exchange(first.0, first.1, Ordering::AcqRel, Ordering::Acquire) {
            Ok(_) => Some(made),
            Err(known) => {
                // SAFETY: Another thread was first. Nothing was taken from this one.
                let _ = unsafe { HeapDestroy(made) };
                Some(HANDLE(known))
            }
        }
    }

    fn take(&self, layout: Layout, flags: HEAP_FLAGS) -> *mut u8 {
        let Some(heap) = self.handle() else {
            return ptr::null_mut();
        };
        if layout.align() <= ALIGNED {
            // SAFETY: The heap is never destroyed.
            return unsafe { HeapAlloc(heap, flags, layout.size()) }.cast();
        }
        let Some(size) = layout.size().checked_add(layout.align()) else {
            return ptr::null_mut();
        };
        // SAFETY: As above.
        let block: *mut u8 = unsafe { HeapAlloc(heap, flags, size) }.cast();
        if block.is_null() {
            return block;
        }
        // The block starts at a multiple of `ALIGNED`, so there is room for its address before the
        // aligned part.
        let offset = layout.align() - (block as usize & (layout.align() - 1));
        // SAFETY: `offset` is at least `ALIGNED` and at most the alignment that was added.
        unsafe {
            let aligned = block.add(offset);
            aligned.cast::<*mut u8>().sub(1).write(block);
            aligned
        }
    }
}

// SAFETY: Blocks come from a Windows heap, which any thread can use, and are as large and as
// aligned as was asked for.
unsafe impl GlobalAlloc for OwnHeap {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        self.take(layout, HEAP_FLAGS(0))
    }

    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        self.take(layout, HEAP_ZERO_MEMORY)
    }

    unsafe fn dealloc(&self, block: *mut u8, layout: Layout) {
        let block = if layout.align() <= ALIGNED {
            block
        } else {
            // SAFETY: `take` left the address of the whole block there.
            unsafe { block.cast::<*mut u8>().sub(1).read() }
        };
        if let Some(heap) = self.handle() {
            // SAFETY: The block came from this heap, and is not used any more.
            let _ = unsafe { HeapFree(heap, HEAP_FLAGS(0), Some(block.cast())) };
        }
    }

    unsafe fn realloc(&self, block: *mut u8, layout: Layout, size: usize) -> *mut u8 {
        if layout.align() <= ALIGNED {
            let Some(heap) = self.handle() else {
                return ptr::null_mut();
            };
            // SAFETY: The block came from this heap.
            return unsafe { HeapReAlloc(heap, HEAP_FLAGS(0), Some(block.cast()), size) }.cast();
        }
        // SAFETY: The caller sees to it that `size` is right for this alignment.
        let moved = self.take(
            unsafe { Layout::from_size_align_unchecked(size, layout.align()) },
            HEAP_FLAGS(0),
        );
        if !moved.is_null() {
            // SAFETY: Both blocks are at least this long, and they are not the same.
            unsafe {
                ptr::copy_nonoverlapping(block, moved, layout.size().min(size));
                self.dealloc(block, layout);
            }
        }
        moved
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn blocks_are_aligned_and_keep_what_is_in_them() {
        let heap = OwnHeap::new();
        for align in [1, 8, 16, 64, 4096] {
            let layout = Layout::from_size_align(100, align).expect("a layout");
            // SAFETY: Each block is used within its size and freed once.
            unsafe {
                let block = heap.alloc_zeroed(layout);
                assert_eq!(block as usize % align, 0);
                assert!((0..100).all(|at| *block.add(at) == 0));
                block.write_bytes(7, 100);
                let block = heap.realloc(block, layout, 100_000);
                assert_eq!(block as usize % align, 0);
                assert!((0..100).all(|at| *block.add(at) == 7));
                heap.dealloc(block, Layout::from_size_align(100_000, align).expect("one"));
            }
        }
    }
}
