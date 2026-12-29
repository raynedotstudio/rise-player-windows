//! Reads what a preset says of an effect.

/// Longer texts than this are damage.
const LONGEST_TEXT: usize = 1 << 20;

/// The numbers and texts of a preset, in order. What is missing is what the effect starts with.
#[derive(Clone, Copy)]
pub(crate) struct Bytes<'a>(pub &'a [u8]);

impl<'a> Bytes<'a> {
    pub fn len(&self) -> usize {
        self.0.len()
    }

    pub fn first(&self) -> Option<u8> {
        self.0.first().copied()
    }

    pub fn take(&mut self, count: usize) -> Option<&'a [u8]> {
        let taken = self.0.get(..count)?;
        self.0 = &self.0[count..];
        Some(taken)
    }

    pub fn next(&mut self) -> Option<i32> {
        let bytes = self.take(4)?;
        Some(i32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]))
    }

    pub fn int(&mut self, otherwise: i32) -> i32 {
        self.next().unwrap_or(otherwise)
    }

    pub fn is(&mut self, otherwise: bool) -> bool {
        self.next().map_or(otherwise, |value| value != 0)
    }

    pub fn float(&mut self, otherwise: f32) -> f32 {
        let value = self.next().map(|value| f32::from_bits(value as u32));
        value.filter(|value| value.is_finite()).unwrap_or(otherwise)
    }

    pub fn colour(&mut self, otherwise: u32) -> u32 {
        self.next().map_or(otherwise, |value| value as u32) & crate::blend::WHITE
    }

    /// How many colours, then the colours.
    pub fn colours(&mut self) -> Vec<u32> {
        let count = self.int(1);
        if !(0..=16).contains(&count) {
            return Vec::new();
        }
        let mut colours = Vec::new();
        while colours.len() < count as usize {
            match self.next() {
                Some(colour) => colours.push(colour as u32 & crate::blend::WHITE),
                None => break,
            }
        }
        colours
    }

    /// A length, then as many letters.
    pub fn text(&mut self) -> String {
        let length = usize::try_from(self.int(0)).unwrap_or(0);
        let letters = self.take(length).unwrap_or_default();
        text_of(&letters[..letters.len().min(LONGEST_TEXT)])
    }

    /// Letters up to a zero, in a place of a fixed size.
    pub fn fixed_text(&mut self, size: usize) -> String {
        self.take(size).map(text_of).unwrap_or_default()
    }

    /// Letters up to a zero.
    pub fn ended_text(&mut self) -> String {
        let length = self.0.iter().take_while(|byte| **byte != 0).count();
        let text = text_of(&self.0[..length]);
        self.0 = self.0.get(length + 1..).unwrap_or_default();
        text
    }

    /// The scripts of an effect: with their lengths, or 256 letters each in an old preset. None when
    /// there are none.
    pub fn scripts<const N: usize>(&mut self) -> Option<[String; N]> {
        if self.first()? == 1 {
            self.take(1);
            return Some([(); N].map(|()| self.text()));
        }
        if self.len() < 256 * N {
            return None;
        }
        Some([(); N].map(|()| self.fixed_text(256)))
    }
}

fn text_of(letters: &[u8]) -> String {
    let letters = letters.iter().take_while(|byte| **byte != 0);
    letters.map(|byte| char::from(*byte)).collect()
}
