//! The software there is for the devices that are connected.

use super::net::Request;
use super::Client;
use crate::devices::firmware::{self, Update};
use crate::text::is_blank;

impl Client {
    /// The newest software for a device such as `iPhone15,2` that has `current`; `None` too when
    /// nobody could be asked.
    pub async fn device_firmware(&self, product_type: &str, current: &str) -> Option<Update> {
        if is_blank(product_type) {
            return None;
        }
        let mut request = Request::get(firmware::url(product_type))
            .header("User-Agent", "RiseMediaPlayer")
            .at_most(8 * 1024 * 1024);
        request.is_extra = true;
        let body = self.net.public(request).await?;
        self.readable("ipsw.me", firmware::read(&body, current))?
    }
}
