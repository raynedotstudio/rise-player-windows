//! How much the app gives up to save memory and processor time, which the listener chooses. Until
//! then it follows how much memory the computer has. What is off screen is made again when it is next
//! shown, so saving more can be felt.

use serde::Serialize;

/// In kilobytes. A computer with exactly this much is balanced.
const LITTLE_MEMORY: u64 = 8 * 1024 * 1024;
const PLENTY_OF_MEMORY: u64 = 18 * 1024 * 1024;

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Plan {
    /// What the settings call it.
    pub name: &'static str,
    /// Whether a page is closed some time after it is left.
    pub closes_pages: bool,
    /// How many of the last pages stay open for longer, so that going between them is instant.
    pub pages_kept: u32,
    pub page_close_delay_ms: u32,
    /// Whether lists out of sight let go of their rows and cards.
    pub rests_lists: bool,
    pub list_rest_delay_ms: u32,
    /// How many pixels of covers that left the screen are kept, at 4 bytes each.
    pub cover_pixels_kept: u32,
    /// Whether the system is offered what the app has not used lately when another app comes to the
    /// front. Memory that nothing uses any more is always given back.
    pub offers_pages: bool,
    /// Whether all of it is given back while the app is in front too, where that can be felt.
    pub trims_fully_in_front: bool,
    /// Whether album and artist pages show moving pictures rather than still ones.
    pub plays_motion_art: bool,
}

const BALANCED: Plan = Plan {
    name: "Balanced",
    closes_pages: true,
    pages_kept: 3,
    page_close_delay_ms: 10_000,
    rests_lists: true,
    list_rest_delay_ms: 12_000,
    cover_pixels_kept: 4_000_000,
    offers_pages: true,
    trims_fully_in_front: false,
    plays_motion_art: true,
};

const AGGRESSIVE: Plan = Plan {
    name: "Aggressive",
    pages_kept: 0,
    page_close_delay_ms: 6_000,
    list_rest_delay_ms: 6_000,
    cover_pixels_kept: 2_000_000,
    trims_fully_in_front: true,
    plays_motion_art: false,
    ..BALANCED
};

const MAXIMUM: Plan = Plan {
    name: "Maximum",
    closes_pages: false,
    rests_lists: false,
    cover_pixels_kept: 24_000_000,
    offers_pages: false,
    ..BALANCED
};

/// The plan for what `App.Performance` is set to, on a computer with so many kilobytes of memory.
pub fn plan(choice: &str, memory: Option<u64>) -> Plan {
    let chosen = [AGGRESSIVE, BALANCED, MAXIMUM]
        .into_iter()
        .find(|plan| plan.name == choice);
    chosen.unwrap_or(match memory {
        Some(memory) if memory < LITTLE_MEMORY => AGGRESSIVE,
        Some(memory) if memory > PLENTY_OF_MEMORY => MAXIMUM,
        _ => BALANCED,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_follows_the_memory_until_one_is_chosen() {
        let gigabytes = |count: u64| Some(count * 1024 * 1024);
        let name = |choice, memory| plan(choice, memory).name;
        assert_eq!(name("Auto", gigabytes(6)), "Aggressive");
        assert_eq!(name("Auto", gigabytes(8)), "Balanced");
        assert_eq!(name("Auto", gigabytes(18)), "Balanced");
        assert_eq!(name("Auto", gigabytes(32)), "Maximum");
        assert_eq!(name("Auto", None), "Balanced");
        assert_eq!(name("Maximum", gigabytes(4)), "Maximum");
        assert_eq!(name("Aggressive", gigabytes(64)), "Aggressive");
        assert!(!plan("Aggressive", None).plays_motion_art);
    }
}
