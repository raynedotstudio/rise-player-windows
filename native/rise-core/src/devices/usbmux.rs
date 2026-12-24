//! Asking an iPhone, iPad or iPod touch what it is, through Apple's service for devices on USB
//! (`usbmuxd`). This much a device tells any computer, paired or not.

use std::io::{self, Read, Write};
use std::thread;
use std::time::Duration;

use serde::Serialize;

use super::plist::{self, Element, Values};

const ANSWER_TIMEOUT: Duration = Duration::from_millis(1500);
/// How long a device that was just plugged in gets to appear.
const APPEAR_PAUSE: Duration = Duration::from_millis(250);
/// Real answers are a few KB.
const MOST_BYTES: usize = 256 * 1024;
/// Port 62078, in the order of the network.
const LOCKDOWN_PORT: u16 = 62078_u16.swap_bytes();

const LIST_DEVICES: u32 = 1;
const CONNECT: u32 = 2;

/// What a device says it is.
#[derive(Debug, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DeviceAnswer {
    pub device_name: String,
    pub device_class: String,
    pub product_type: String,
    pub product_version: String,
    pub device_color: String,
    pub device_enclosure_color: String,
    pub hardware_model: String,
    pub serial_number: String,
    pub model_number: String,
    pub unique_device_id: String,
}

trait Stream: Read + Write {}
impl<T: Read + Write> Stream for T {}

#[cfg(windows)]
fn connect() -> io::Result<Box<dyn Stream>> {
    use std::net::{Ipv4Addr, SocketAddr, TcpStream};
    const CONNECT_TIMEOUT: Duration = Duration::from_secs(1);
    let address = SocketAddr::from((Ipv4Addr::LOCALHOST, 27015));
    let stream = TcpStream::connect_timeout(&address, CONNECT_TIMEOUT)?;
    stream.set_read_timeout(Some(ANSWER_TIMEOUT))?;
    stream.set_write_timeout(Some(ANSWER_TIMEOUT))?;
    Ok(Box::new(stream))
}

#[cfg(unix)]
fn connect() -> io::Result<Box<dyn Stream>> {
    let stream = std::os::unix::net::UnixStream::connect("/var/run/usbmuxd")?;
    stream.set_read_timeout(Some(ANSWER_TIMEOUT))?;
    stream.set_write_timeout(Some(ANSWER_TIMEOUT))?;
    Ok(Box::new(stream))
}

/// What the device with this identifier says it is, or the first when it is not known or not there.
/// `None` without Apple's service, or with the device locked: the shell has other ways to know.
pub fn ask(udid: &str) -> Option<DeviceAnswer> {
    ask_through(&mut connect, udid).ok().flatten()
}

fn ask_through(
    connect: &mut dyn FnMut() -> io::Result<Box<dyn Stream>>,
    udid: &str,
) -> io::Result<Option<DeviceAnswer>> {
    let mut device = find(&mut *connect()?, udid)?;
    if device.is_none() {
        thread::sleep(APPEAR_PAUSE);
        device = find(&mut *connect()?, udid)?;
    }
    let Some(device) = device else {
        return Ok(None);
    };

    let mut stream = connect()?;
    let request = format!(
        "<key>MessageType</key><string>Connect</string><key>DeviceID</key><integer>{device}</integer>\
         <key>PortNumber</key><integer>{LOCKDOWN_PORT}</integer>"
    );
    let answer = plist::values(&ask_service(&mut *stream, CONNECT, &request)?);
    if !matches!(answer.text("Number"), "" | "0") {
        return Ok(None);
    }
    // From here on the device itself answers.
    let answer = ask_device(&mut *stream, "")?;
    let Some(list) = Element::parse(&answer) else {
        return Ok(None);
    };
    let values = value_of(&list).filter(|value| value.is_dict());
    let values = values.map(Element::values).unwrap_or_default();
    let mut colour = values.text("DeviceEnclosureColor").to_owned();
    if colour.is_empty() {
        let key = "<key>Key</key><string>DeviceEnclosureColor</string>";
        let list = Element::parse(&ask_device(&mut *stream, key)?);
        let value = list.as_ref().and_then(value_of).and_then(Element::scalar);
        colour = value.unwrap_or_default().to_owned();
    }
    Ok(Some(DeviceAnswer::new(&values, colour)))
}

impl DeviceAnswer {
    fn new(values: &Values, device_enclosure_color: String) -> Self {
        let text = |key: &str| values.text(key).to_owned();
        Self {
            device_name: text("DeviceName"),
            device_class: text("DeviceClass"),
            product_type: text("ProductType"),
            product_version: text("ProductVersion"),
            device_color: text("DeviceColor"),
            device_enclosure_color,
            hardware_model: text("HardwareModel"),
            serial_number: text("SerialNumber"),
            model_number: text("ModelNumber"),
            unique_device_id: text("UniqueDeviceID"),
        }
    }
}

/// The device's answer: a dictionary of everything, or the one value that was asked for.
fn value_of(list: &Element) -> Option<&Element> {
    list.child("dict")?.entry("Value")
}

fn plain(udid: &str) -> String {
    udid.replace('-', "").trim().to_lowercase()
}

/// The number the service has for a device.
fn find(stream: &mut dyn Stream, udid: &str) -> io::Result<Option<i32>> {
    let request = "<key>MessageType</key><string>ListDevices</string>";
    let answer = ask_service(stream, LIST_DEVICES, request)?;
    let list = Element::parse(&answer);
    let devices = list
        .as_ref()
        .and_then(|list| list.child("dict")?.child("array"));
    let wanted = plain(udid);
    let mut first = None;
    for device in devices.iter().flat_map(|array| array.elements("dict")) {
        let Ok(number) = device.values().text("DeviceID").parse() else {
            continue;
        };
        let about = device.child("dict").map(Element::values);
        let serial = about.map(|about| plain(about.text("SerialNumber")));
        if wanted.is_empty() || serial.as_ref() == Some(&wanted) {
            return Ok(Some(number));
        }
        first.get_or_insert(number);
    }
    Ok(first)
}

fn list_with(content: &str) -> String {
    format!("<plist version=\"1.0\"><dict>{content}</dict></plist>")
}

/// Asks the service itself. A message starts with its size, version, kind and number.
fn ask_service(stream: &mut dyn Stream, number: u32, request: &str) -> io::Result<String> {
    const HEADER: usize = 16;
    const VERSION: u32 = 1;
    const PROPERTY_LIST: u32 = 8;
    let body = list_with(request);
    let size = u32::try_from(HEADER + body.len()).map_err(io::Error::other)?;
    let mut message: Vec<u8> = [size, VERSION, PROPERTY_LIST, number]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect();
    message.extend(body.into_bytes());
    stream.write_all(&message)?;

    let mut header = [0; HEADER];
    stream.read_exact(&mut header)?;
    let size = u32::from_le_bytes([header[0], header[1], header[2], header[3]]);
    read_text(stream, (size as usize).saturating_sub(HEADER))
}

/// Asks the device. A message starts with its size.
fn ask_device(stream: &mut dyn Stream, request: &str) -> io::Result<String> {
    let body = list_with(&format!(
        "<key>Request</key><string>GetValue</string>{request}"
    ));
    let size = u32::try_from(body.len()).map_err(io::Error::other)?;
    let mut message = size.to_be_bytes().to_vec();
    message.extend(body.into_bytes());
    stream.write_all(&message)?;

    let mut size = [0; 4];
    stream.read_exact(&mut size)?;
    read_text(stream, u32::from_be_bytes(size) as usize)
}

fn read_text(stream: &mut dyn Stream, size: usize) -> io::Result<String> {
    if size == 0 || size > MOST_BYTES {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut text = vec![0; size];
    stream.read_exact(&mut text)?;
    Ok(String::from_utf8_lossy(&text).into_owned())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::VecDeque;
    use std::io::Cursor;

    /// A service that gives these answers whatever it is asked.
    struct Script(Cursor<Vec<u8>>);

    impl Read for Script {
        fn read(&mut self, into: &mut [u8]) -> io::Result<usize> {
            self.0.read(into)
        }
    }

    impl Write for Script {
        fn write(&mut self, from: &[u8]) -> io::Result<usize> {
            Ok(from.len())
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }

    fn of_service(content: &str) -> Vec<u8> {
        let body = list_with(content);
        let size = u32::try_from(body.len() + 16).expect("size");
        let mut answer = size.to_le_bytes().to_vec();
        answer.extend([0; 12]);
        answer.extend(body.into_bytes());
        answer
    }

    fn of_device(content: &str) -> Vec<u8> {
        let body = list_with(content);
        let size = u32::try_from(body.len()).expect("size");
        [size.to_be_bytes().to_vec(), body.into_bytes()].concat()
    }

    fn run(udid: &str, streams: Vec<Vec<u8>>) -> io::Result<Option<DeviceAnswer>> {
        let mut streams = VecDeque::from(streams);
        ask_through(
            &mut || {
                let next = streams
                    .pop_front()
                    .ok_or(io::ErrorKind::ConnectionRefused)?;
                Ok(Box::new(Script(Cursor::new(next))))
            },
            udid,
        )
    }

    const TWO_DEVICES: &str = "<key>DeviceList</key><array>\
        <dict><key>DeviceID</key><integer>3</integer><key>Properties</key><dict><key>SerialNumber</key><string>aa-bb</string></dict></dict>\
        <dict><key>DeviceID</key><integer>4</integer><key>Properties</key><dict><key>SerialNumber</key><string>cc-dd</string></dict></dict>\
        </array>";

    #[test]
    fn a_device_is_found_by_its_identifier() {
        let find = |udid: &str| {
            let mut script = Script(Cursor::new(of_service(TWO_DEVICES)));
            find(&mut script, udid).expect("an answer")
        };
        assert_eq!(find("CCDD"), Some(4));
        assert_eq!(find(""), Some(3));
        assert_eq!(find("unknown"), Some(3));
    }

    #[test]
    fn a_device_says_what_it_is() {
        let talk = [
            of_service("<key>Number</key><integer>0</integer>"),
            of_device("<key>Value</key><dict><key>DeviceName</key><string>Phone</string><key>ProductType</key><string>iPhone15,2</string></dict>"),
            of_device("<key>Value</key><string>5</string>"),
        ];
        let answer = run("cc-dd", vec![of_service(TWO_DEVICES), talk.concat()]);
        let answer = answer.expect("no error").expect("an answer");
        assert_eq!(answer.device_name, "Phone");
        assert_eq!(answer.product_type, "iPhone15,2");
        assert_eq!(answer.device_enclosure_color, "5");
    }

    #[test]
    fn a_refusal_or_nonsense_is_no_answer() {
        let refused = of_service("<key>Number</key><integer>3</integer>");
        let streams = vec![of_service(TWO_DEVICES), refused];
        assert_eq!(run("", streams).expect("no error"), None);
        assert!(run("", vec![vec![0xFF; 40]]).is_err());
        assert!(run("", Vec::new()).is_err());
    }
}
