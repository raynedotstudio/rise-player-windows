//! Sound that is made while it is played, dressed as a WAV file so that any engine can play it.

pub const HEADER_BYTES: usize = 44;

/// How a sample is written. All of them are stereo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Format {
    /// Whole numbers of 16 bits, as on a CD.
    Whole,
    /// Floating-point numbers of 32 bits.
    Float,
}

/// The start of a WAV file with `bytes` of sound.
pub fn header(format: Format, sample_rate: u32, bytes: u32) -> [u8; HEADER_BYTES] {
    let (tag, sample_bytes) = match format {
        Format::Whole => (1_u16, 2_u16),
        Format::Float => (3, 4),
    };
    let frame_bytes = sample_bytes * 2;
    let mut header = [0; HEADER_BYTES];
    let parts: [&[u8]; 13] = [
        b"RIFF",
        &(36 + bytes).to_le_bytes(),
        b"WAVE",
        b"fmt ",
        &16_u32.to_le_bytes(),
        &tag.to_le_bytes(),
        &2_u16.to_le_bytes(),
        &sample_rate.to_le_bytes(),
        &(sample_rate * u32::from(frame_bytes)).to_le_bytes(),
        &frame_bytes.to_le_bytes(),
        &(sample_bytes * 8).to_le_bytes(),
        b"data",
        &bytes.to_le_bytes(),
    ];
    header.copy_from_slice(&parts.concat());
    header
}

/// A file that can be read from anywhere.
#[allow(clippy::len_without_is_empty)]
pub trait Source: Send {
    /// The length of the file in bytes.
    fn len(&self) -> u64;

    fn position(&mut self) -> &mut u64;

    /// The bytes that are at hand from the current place on, which is before the end. `None` when
    /// they cannot be had.
    fn here(&mut self) -> Option<&[u8]>;

    /// Goes to a place in the file. False when it has none such.
    fn seek(&mut self, position: u64) -> bool {
        let inside = position <= self.len();
        if inside {
            *self.position() = position;
        }
        inside
    }

    /// Fills `buffer`, or what is left of the file. `None` when it cannot be read here.
    fn read(&mut self, buffer: &mut [u8]) -> Option<usize> {
        let mut written = 0;
        while written < buffer.len() && *self.position() < self.len() {
            let Some(bytes) = self.here() else {
                return (written > 0).then_some(written);
            };
            let count = bytes.len().min(buffer.len() - written);
            buffer[written..written + count].copy_from_slice(&bytes[..count]);
            written += count;
            *self.position() += count as u64;
        }
        Some(written)
    }
}
