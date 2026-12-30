//! Linux and macOS know the way to every address, and tell when the ways change.

use std::net::UdpSocket;
use std::time::Duration;

/// After a change more are likely, and a new network takes a moment to be of use.
const SETTLES: Duration = Duration::from_millis(500);
/// Between two looks where the system does not tell of changes.
const OTHERWISE: Duration = Duration::from_secs(15);

pub fn watch(refresh: fn()) {
    let changes = Changes::listen();
    loop {
        refresh();
        match &changes {
            Some(changes) if changes.wait() => std::thread::sleep(SETTLES),
            _ => std::thread::sleep(OTHERWISE),
        }
    }
}

/// Whether there is a way out. Nothing is sent: connecting only has the system look for one.
pub fn ask() -> Option<bool> {
    // Public name servers, which stand for the internet.
    let ways = [
        ("0.0.0.0:0", "1.1.1.1:53"),
        ("[::]:0", "[2606:4700:4700::1111]:53"),
    ];
    let is_open = |(from, to)| UdpSocket::bind(from).is_ok_and(|from| from.connect(to).is_ok());
    Some(ways.into_iter().any(is_open))
}

/// The socket on which the system tells of new and lost ways.
struct Changes(libc::c_int);

impl Changes {
    #[cfg(target_os = "linux")]
    fn listen() -> Option<Self> {
        // SAFETY: a plain call.
        let socket = unsafe {
            libc::socket(
                libc::AF_NETLINK,
                libc::SOCK_RAW | libc::SOCK_CLOEXEC,
                libc::NETLINK_ROUTE,
            )
        };
        let changes = (socket >= 0).then_some(Self(socket))?;
        // SAFETY: all zeros is a valid address.
        let mut address: libc::sockaddr_nl = unsafe { std::mem::zeroed() };
        address.nl_family = libc::AF_NETLINK as libc::sa_family_t;
        address.nl_groups = (libc::RTMGRP_IPV4_ROUTE | libc::RTMGRP_IPV6_ROUTE) as u32;
        let size = std::mem::size_of_val(&address) as libc::socklen_t;
        // SAFETY: the address outlives the call, and its size is right.
        let bound = unsafe { libc::bind(socket, std::ptr::from_ref(&address).cast(), size) };
        (bound == 0).then_some(changes)
    }

    #[cfg(not(target_os = "linux"))]
    fn listen() -> Option<Self> {
        // SAFETY: a plain call.
        let socket = unsafe { libc::socket(libc::PF_ROUTE, libc::SOCK_RAW, 0) };
        (socket >= 0).then_some(Self(socket))
    }

    /// Waits for a change. `false` when it cannot.
    fn wait(&self) -> bool {
        // What has changed does not matter, as everything is asked again.
        let mut news = [0_u8; 4096];
        // SAFETY: the buffer is as long as is said.
        let read = unsafe { libc::recv(self.0, news.as_mut_ptr().cast(), news.len(), 0) };
        read > 0
    }
}

impl Drop for Changes {
    fn drop(&mut self) {
        // SAFETY: the socket is ours.
        unsafe { libc::close(self.0) };
    }
}
