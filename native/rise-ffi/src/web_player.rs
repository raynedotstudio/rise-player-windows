//! What a music service's own web player is doing, for a transport that asks several times a
//! second. Everything else about the players goes through `rise_client_call`.

use rise_core::streaming::model::Provider;

use crate::abi::{guard, handle_arg, write_out, FfiError, RiseStatus};
use crate::client::RiseClient;

/// Whose web player it is.
#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RiseWebService {
    AppleMusic = 0,
    Spotify = 1,
}

/// What the transport shows. The length is 0 while it is not known.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct RiseWebState {
    pub playing: bool,
    pub has_media: bool,
    pub is_station: bool,
    pub position_ms: i64,
    pub duration_ms: i64,
}

/// Writes what the player of `service`, a `RiseWebService`, is doing now. The position goes on
/// between the player's own reports, but only while there is sound.
///
/// # Safety
/// `client` must be a live handle; `out` writable.
#[no_mangle]
pub unsafe extern "C" fn rise_client_player_state(
    client: *const RiseClient,
    service: i32,
    out: *mut RiseWebState,
) -> RiseStatus {
    guard(|| {
        let provider = match service {
            s if s == RiseWebService::AppleMusic as i32 => Provider::AppleMusic,
            s if s == RiseWebService::Spotify as i32 => Provider::Spotify,
            other => {
                return Err(FfiError::invalid(format!(
                    "{other} is not a service with a web player"
                )))
            }
        };
        // SAFETY: caller contract.
        let state = unsafe { handle_arg(client, "client") }?
            .client
            .player_state(provider);
        let state = RiseWebState {
            playing: state.is_playing,
            has_media: state.has_media,
            is_station: state.is_station,
            position_ms: state.position,
            duration_ms: state.duration,
        };
        // SAFETY: caller contract.
        unsafe { write_out(out, state, "out") }
    })
}
