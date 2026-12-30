//! The separate equaliser app, which shares what is chosen in either.

use std::path::{Path, PathBuf};

use crate::shell;

const ADDRESS: &str = "risems-equaliser://open";
const PROGRAM: &str = "RiseMS.Equaliser";

/// Whether it is installed, or in `folder`, where the player is.
pub fn is_there(folder: &Path) -> bool {
    shell::can_open_link(ADDRESS) || beside(folder).is_some()
}

/// Shows it.
pub fn open(folder: &Path) -> Result<(), String> {
    if shell::can_open_link(ADDRESS) && shell::open_link(ADDRESS) {
        return Ok(());
    }
    let missing =
        || "The equaliser could not be started. Install it from the releases page.".to_owned();
    let program = beside(folder).ok_or_else(missing)?;
    shell::start_program(&program, &[]).map_err(|error| error.to_string())
}

fn beside(folder: &Path) -> Option<PathBuf> {
    let program = folder.join(format!("{PROGRAM}{}", std::env::consts::EXE_SUFFIX));
    program.is_file().then_some(program)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_can_be_beside_the_player() {
        let folder = std::env::temp_dir().join(format!("rise-equaliser-{}", std::process::id()));
        std::fs::create_dir_all(&folder).expect("a folder");
        assert_eq!(beside(&folder), None);
        let program = folder.join(format!("{PROGRAM}{}", std::env::consts::EXE_SUFFIX));
        std::fs::write(&program, b"").expect("a file");
        assert_eq!(beside(&folder), Some(program));
        assert!(is_there(&folder));
        std::fs::remove_dir_all(&folder).expect("tidied up");
    }
}
