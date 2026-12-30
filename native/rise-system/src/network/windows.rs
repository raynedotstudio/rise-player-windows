//! Windows checks by itself whether the internet can be reached.

use windows::Networking::Connectivity::{
    NetworkConnectivityLevel, NetworkInformation, NetworkStatusChangedEventHandler,
};
use windows::Win32::System::Com::CoIncrementMTAUsage;

pub fn watch(refresh: fn()) {
    // Without a change the threads that are told come and go, so COM has to stay by itself.
    // SAFETY: a plain call. It is never undone, as this goes on for as long as the app does.
    let _ = unsafe { CoIncrementMTAUsage() };
    let changed = NetworkStatusChangedEventHandler::new(move |_| {
        refresh();
        Ok(())
    });
    // Without it only the first answer counts.
    let _ = NetworkInformation::NetworkStatusChanged(&changed);
    refresh();
}

pub fn ask() -> Option<bool> {
    // No profile means no network, which Windows reports as an error without a code.
    let level = match NetworkInformation::GetInternetConnectionProfile() {
        Ok(profile) => profile.GetNetworkConnectivityLevel().ok()?,
        Err(error) if error.code().is_ok() => NetworkConnectivityLevel::None,
        Err(_) => return None,
    };
    Some(level == NetworkConnectivityLevel::InternetAccess)
}
