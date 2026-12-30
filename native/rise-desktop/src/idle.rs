//! Whether anybody is using the computer, to do work when it will not be noticed.

use serde::Serialize;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Use {
    /// For how long the mouse and keyboard have been left alone. `None` when the system does not say.
    pub idle_ms: Option<u64>,
    /// Whether this app is the one in front. Said to be so when the system does not tell.
    pub is_in_front: bool,
}

pub fn now() -> Use {
    Use {
        idle_ms: sys::idle_ms(),
        is_in_front: sys::is_in_front(),
    }
}

#[cfg(windows)]
mod sys {
    use windows::Win32::System::SystemInformation::GetTickCount;
    use windows::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};
    use windows::Win32::UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowThreadProcessId};

    pub fn idle_ms() -> Option<u64> {
        let mut input = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        // SAFETY: The size is filled in, and it can be written to.
        if !unsafe { GetLastInputInfo(&mut input) }.as_bool() {
            return None;
        }
        // SAFETY: It takes nothing.
        let now = unsafe { GetTickCount() };
        // The clock wraps, and so does the difference.
        Some(now.wrapping_sub(input.dwTime).into())
    }

    pub fn is_in_front() -> bool {
        let mut process = 0;
        // SAFETY: Any window will do, also none, and the number can be written to.
        unsafe { GetWindowThreadProcessId(GetForegroundWindow(), Some(&mut process)) };
        process == std::process::id()
    }
}

#[cfg(target_os = "linux")]
mod sys {
    use zbus::blocking::Connection;

    pub fn idle_ms() -> Option<u64> {
        let bus = Connection::session().ok()?;
        // GNOME's own way, then the one that KDE and others have.
        let monitor = "/org/gnome/Mutter/IdleMonitor/Core";
        bus.call_method(
            Some("org.gnome.Mutter.IdleMonitor"),
            monitor,
            Some("org.gnome.Mutter.IdleMonitor"),
            "GetIdletime",
            &(),
        )
        .ok()
        .and_then(|answer| answer.body().deserialize::<u64>().ok())
        .or_else(|| {
            let saver = "org.freedesktop.ScreenSaver";
            let answer = bus
                .call_method(
                    Some(saver),
                    "/org/freedesktop/ScreenSaver",
                    Some(saver),
                    "GetSessionIdleTime",
                    &(),
                )
                .ok()?;
            Some(answer.body().deserialize::<u32>().ok()?.into())
        })
    }

    /// A Wayland desktop does not tell an app which one is in front.
    pub fn is_in_front() -> bool {
        true
    }
}

#[cfg(target_os = "macos")]
mod sys {
    use objc2_app_kit::NSRunningApplication;

    #[link(name = "CoreGraphics", kind = "framework")]
    extern "C" {
        fn CGEventSourceSecondsSinceLastEventType(state: i32, kind: u32) -> f64;
    }

    pub fn idle_ms() -> Option<u64> {
        const SESSION: i32 = 0;
        const ANY: u32 = u32::MAX;
        // SAFETY: Both are values it knows.
        let seconds = unsafe { CGEventSourceSecondsSinceLastEventType(SESSION, ANY) };
        (seconds >= 0.0).then_some((seconds * 1000.0) as u64)
    }

    pub fn is_in_front() -> bool {
        NSRunningApplication::currentApplication().isActive()
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn it_can_be_asked() {
        let first = super::now();
        assert_eq!(first.idle_ms.is_some(), super::now().idle_ms.is_some());
    }
}
