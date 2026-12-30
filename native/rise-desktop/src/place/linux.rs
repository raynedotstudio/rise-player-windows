//! Asks GeoClue, which most desktops have. It asks the listener itself when that is needed.

use super::{Access, Point};
use std::sync::mpsc;
use std::time::Duration;
use zbus::blocking::{Connection, Proxy};
use zbus::zvariant::{ObjectPath, OwnedObjectPath};

const SERVICE: &str = "org.freedesktop.GeoClue2";

/// GeoClue does not say when the permission changes: it is asked each time.
pub fn watch(_tell: impl Fn() + Send + Sync + 'static) -> Result<(), String> {
    Ok(())
}

pub fn access() -> Result<Access, String> {
    Ok(Access::Allowed)
}

pub fn ask(tell: impl Fn(Access) + Send + Sync + 'static) -> Result<(), String> {
    tell(Access::Allowed);
    Ok(())
}

/// Where the computer is. Takes up to eight seconds.
pub fn here() -> Result<Point, String> {
    let (sender, receiver) = mpsc::channel();
    // Waiting for a signal has no end of its own.
    std::thread::spawn(move || {
        let _ = sender.send(find().map_err(|error| error.to_string()));
    });
    receiver
        .recv_timeout(Duration::from_secs(8))
        .unwrap_or_else(|_| Err("GeoClue did not answer in time".to_owned()))
}

fn find() -> zbus::Result<Point> {
    /// As exact as a city.
    const CITY: u32 = 4;
    let bus = Connection::system()?;
    let manager = Proxy::new(
        &bus,
        SERVICE,
        "/org/freedesktop/GeoClue2/Manager",
        "org.freedesktop.GeoClue2.Manager",
    )?;
    let client: OwnedObjectPath = manager.call("GetClient", &())?;
    let client = Proxy::new(&bus, SERVICE, client, "org.freedesktop.GeoClue2.Client")?;
    client.set_property("DesktopId", "rise-player")?;
    client.set_property("RequestedAccuracyLevel", CITY)?;
    let mut updates = client.receive_signal("LocationUpdated")?;
    client.call_method("Start", &())?;
    let update = updates
        .next()
        .ok_or_else(|| zbus::Error::Failure("GeoClue went away".to_owned()))?;
    let body = update.body();
    let (_, new): (ObjectPath<'_>, ObjectPath<'_>) = body.deserialize()?;
    let location = Proxy::new(&bus, SERVICE, new, "org.freedesktop.GeoClue2.Location")?;
    let point = Point {
        latitude: location.get_property("Latitude")?,
        longitude: location.get_property("Longitude")?,
    };
    client.call_method("Stop", &())?;
    Ok(point)
}
