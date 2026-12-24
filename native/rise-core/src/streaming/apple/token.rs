//! The developer token of Apple's web player: a signed JWT whose payload says when it expires.

use crate::streaming::node::{parse, Node};
use crate::text::decode_base64url;

/// When the token expires, in Unix seconds; `None` when it does not say.
pub fn expires_at(token: &str) -> Option<i64> {
    let mut parts = token.split('.');
    let payload = parts.nth(1)?;
    if parts.count() != 1 {
        return None;
    }
    let payload = parse(&decode_base64url(payload)?).ok()?;
    Node::of(&payload).long("exp")
}
