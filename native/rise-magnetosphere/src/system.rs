//! What is asked of the system itself: memory that code can be put in, memory that `rise-visual`
//! sees too, and a stack for code that was made for macOS.

#[cfg_attr(windows, path = "system/windows.rs")]
#[cfg_attr(unix, path = "system/unix.rs")]
mod sys;

pub use sys::{allocate, free, on_a_whole_stack, open_shared, protect, release, reserve};

/// All of it is there from the start.
const STACK_SIZE: usize = 4 << 20;

type Work = fn() -> Result<(), String>;

/// What memory is for, once it has been written.
#[derive(Debug, Clone, Copy)]
pub enum Use {
    Read,
    Run,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn code_runs_once_it_is_allowed_to() {
        const SIZE: usize = 1 << 14;
        // mov eax, 7; ret
        const CODE: [u8; 6] = [0xB8, 7, 0, 0, 0, 0xC3];
        let memory = reserve(SIZE).expect("memory");
        // SAFETY: there is room for the code, and it does what its type says.
        unsafe {
            memory.copy_from_nonoverlapping(CODE.as_ptr(), CODE.len());
            protect(memory, SIZE, Use::Run).expect("allowed");
            let run: extern "sysv64" fn() -> i32 = std::mem::transmute(memory);
            assert_eq!(run(), 7);
            release(memory, SIZE);
        }
    }

    #[test]
    fn what_goes_wrong_on_the_stack_is_told() {
        assert_eq!(on_a_whole_stack(|| Ok(())), Ok(()));
        assert_eq!(on_a_whole_stack(|| Err("no".into())), Err("no".to_owned()));
        assert!(on_a_whole_stack(|| panic!("on purpose")).is_err());
    }
}
