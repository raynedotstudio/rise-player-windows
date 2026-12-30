use super::{Access, Point};
use crate::said;
use std::sync::OnceLock;
use windows::core::Interface;
use windows::core::{Result, HSTRING};
use windows::Devices::Geolocation::{GeolocationAccessStatus, Geolocator};
use windows::Foundation::TypedEventHandler;
use windows::Foundation::{AsyncOperationCompletedHandler, IReference, PropertyValue, TimeSpan};
use windows::Security::Authorization::AppCapabilityAccess::{
    AppCapability, AppCapabilityAccessStatus,
};

fn permission() -> Result<AppCapability> {
    static PERMISSION: OnceLock<AppCapability> = OnceLock::new();
    if let Some(known) = PERMISSION.get() {
        return Ok(known.clone());
    }
    let made = AppCapability::Create(&HSTRING::from("location"))?;
    Ok(PERMISSION.get_or_init(|| made).clone())
}

/// Tells when the listener has given or taken back the permission.
pub fn watch(tell: impl Fn() + Send + Sync + 'static) -> std::result::Result<(), String> {
    let told = TypedEventHandler::new(move |_, _| {
        tell();
        Ok(())
    });
    permission()
        .and_then(|permission| permission.AccessChanged(&told))
        .map(drop)
        .map_err(|error| said(&error))
}

pub fn access() -> std::result::Result<Access, String> {
    let status = permission()
        .and_then(|permission| permission.CheckAccess())
        .map_err(|error| said(&error))?;
    Ok(if status == AppCapabilityAccessStatus::Allowed {
        Access::Allowed
    } else {
        Access::NotAllowed
    })
}

/// Asks the listener for permission. Must be called on the thread of the app's windows, and does
/// not wait: the answer comes on another one.
pub fn ask(tell: impl Fn(Access) + Send + Sync + 'static) -> std::result::Result<(), String> {
    let asked = || -> Result<()> {
        Geolocator::RequestAccessAsync()?.SetCompleted(&AsyncOperationCompletedHandler::new(
            move |answer, _| {
                let answer = answer.as_ref().and_then(|answer| answer.GetResults().ok());
                tell(match answer {
                    Some(GeolocationAccessStatus::Allowed) => Access::Allowed,
                    _ => Access::NotAllowed,
                });
                Ok(())
            },
        ))
    };
    asked().map_err(|error| said(&error))
}

/// Where the computer is. Takes up to eight seconds.
pub fn here() -> std::result::Result<Point, String> {
    const SECOND: i64 = 10_000_000;
    let find = || -> Result<Point> {
        let finder = Geolocator::new()?;
        let metres: IReference<u32> = PropertyValue::CreateUInt32(5000)?.cast()?;
        finder.SetDesiredAccuracyInMeters(&metres)?;
        let (age, wait) = (24 * 60 * 60 * SECOND, 8 * SECOND);
        let found = finder
            .GetGeopositionAsyncWithAgeAndTimeout(
                TimeSpan { Duration: age },
                TimeSpan { Duration: wait },
            )?
            .get()?;
        let at = found.Coordinate()?.Point()?.Position()?;
        Ok(Point {
            latitude: at.Latitude,
            longitude: at.Longitude,
        })
    };
    find().map_err(|error| said(&error))
}
