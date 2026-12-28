//! Where the system has no web view that plays protected sound.

use std::path::PathBuf;

use rise_core::streaming::client::Order;
use rise_core::streaming::model::Provider;

use super::{Done, Listener};

pub const ARGUMENTS: &str = "";

#[derive(Debug)]
pub struct Views;

impl Views {
    pub fn new(_folder: PathBuf, _listener: Listener) -> Self {
        Self
    }

    #[allow(clippy::unused_self)]
    pub fn order(&self, _provider: Provider, _order: Order, done: Done) {
        done(Err("This system has no web view that can play it.".into()));
    }
}
