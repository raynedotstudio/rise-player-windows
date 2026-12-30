use super::{Access, Point};
use objc2::rc::Retained;
use objc2::runtime::ProtocolObject;
use objc2::{define_class, msg_send, AllocAnyThread, DefinedClass};
use objc2_core_location::{
    kCLLocationAccuracyKilometer, CLAuthorizationStatus, CLLocation, CLLocationManager,
    CLLocationManagerDelegate,
};
use objc2_foundation::{NSArray, NSDate, NSError, NSObject, NSObjectProtocol, NSRunLoop};
use std::cell::RefCell;
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

type Tell = Box<dyn Fn() + Send + Sync>;
static CHANGED: Mutex<Option<Tell>> = Mutex::new(None);

struct Found {
    answer: RefCell<Option<Result<Point, String>>>,
}

define_class!(
    // SAFETY: NSObject has no demands on what is made from it, and nothing is dropped by hand.
    #[unsafe(super(NSObject))]
    #[ivars = Found]
    struct Finder;

    unsafe impl NSObjectProtocol for Finder {}

    unsafe impl CLLocationManagerDelegate for Finder {
        #[unsafe(method(locationManager:didUpdateLocations:))]
        fn found(&self, _: &CLLocationManager, places: &NSArray<CLLocation>) {
            if let Some(place) = places.lastObject() {
                // SAFETY: It only reads.
                let at = unsafe { place.coordinate() };
                *self.ivars().answer.borrow_mut() = Some(Ok(Point {
                    latitude: at.latitude,
                    longitude: at.longitude,
                }));
            }
        }

        #[unsafe(method(locationManager:didFailWithError:))]
        fn failed(&self, _: &CLLocationManager, error: &NSError) {
            *self.ivars().answer.borrow_mut() = Some(Err(error.localizedDescription().to_string()));
        }
    }
);

/// macOS tells only the one that asks, so what an answer changed is told from there.
pub fn watch(tell: impl Fn() + Send + Sync + 'static) -> Result<(), String> {
    *CHANGED.lock().unwrap_or_else(PoisonError::into_inner) = Some(Box::new(tell));
    Ok(())
}

fn status() -> CLAuthorizationStatus {
    // SAFETY: A new one can be asked on any thread.
    unsafe { CLLocationManager::new().authorizationStatus() }
}

pub fn access() -> Result<Access, String> {
    let status = status();
    let is_allowed = status == CLAuthorizationStatus::AuthorizedAlways
        || status == CLAuthorizationStatus::AuthorizedWhenInUse;
    Ok(if is_allowed {
        Access::Allowed
    } else {
        Access::NotAllowed
    })
}

/// Asks the listener for permission. The answer comes on another thread.
pub fn ask(tell: impl Fn(Access) + Send + Sync + 'static) -> Result<(), String> {
    std::thread::spawn(move || {
        // SAFETY: It is used on this thread only, whose run loop runs below.
        let manager = unsafe { CLLocationManager::new() };
        if status() == CLAuthorizationStatus::NotDetermined {
            // SAFETY: As above.
            unsafe { manager.requestWhenInUseAuthorization() };
            let end = Instant::now() + Duration::from_secs(120);
            while status() == CLAuthorizationStatus::NotDetermined && Instant::now() < end {
                run_for_a_moment();
            }
            if let Some(changed) = &*CHANGED.lock().unwrap_or_else(PoisonError::into_inner) {
                changed();
            }
        }
        tell(access().unwrap_or(Access::NotAllowed));
    });
    Ok(())
}

fn run_for_a_moment() {
    let started = Instant::now();
    let moment = Duration::from_millis(100);
    NSRunLoop::currentRunLoop()
        .runUntilDate(&NSDate::dateWithTimeIntervalSinceNow(moment.as_secs_f64()));
    // Without anything to wait for it returns at once.
    std::thread::sleep(moment.saturating_sub(started.elapsed()));
}

/// Where the computer is. Takes up to eight seconds.
pub fn here() -> Result<Point, String> {
    // A thread of its own, as its run loop has to run.
    std::thread::spawn(|| {
        let finder = Finder::alloc().set_ivars(Found {
            answer: RefCell::new(None),
        });
        // SAFETY: The signature is that of `init`.
        let finder: Retained<Finder> = unsafe { msg_send![super(finder), init] };
        // SAFETY: All of it is used on this thread only, and the finder outlives the manager's use.
        let manager = unsafe {
            let manager = CLLocationManager::new();
            manager.setDelegate(Some(ProtocolObject::from_ref(&*finder)));
            manager.setDesiredAccuracy(kCLLocationAccuracyKilometer);
            manager.requestLocation();
            manager
        };
        let end = Instant::now() + Duration::from_secs(8);
        while finder.ivars().answer.borrow().is_none() && Instant::now() < end {
            run_for_a_moment();
        }
        // SAFETY: As above.
        unsafe { manager.setDelegate(None) };
        let answer = finder.ivars().answer.borrow_mut().take();
        answer.unwrap_or_else(|| Err("macOS did not answer in time".to_owned()))
    })
    .join()
    .unwrap_or_else(|_| Err("looking for the place went wrong".to_owned()))
}
