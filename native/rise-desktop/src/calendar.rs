//! An event as a file, which any calendar app opens, and asks before it adds it.

use serde::Deserialize;

/// Moments are Unix milliseconds.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Occasion {
    pub id: String,
    pub name: String,
    pub place: String,
    pub starts_at: i64,
    /// Taken to be three hours later when it is not known.
    pub ends_at: Option<i64>,
}

/// The file. `now` is when it is made.
pub fn file_of(occasion: &Occasion, now: i64) -> String {
    const THREE_HOURS: i64 = 3 * 60 * 60 * 1000;
    let end = occasion.ends_at.unwrap_or(occasion.starts_at + THREE_HOURS);
    [
        "BEGIN:VCALENDAR",
        "VERSION:2.0",
        "PRODID:-//Rise Player//Concerts//EN",
        "BEGIN:VEVENT",
        &format!("UID:{}", occasion.id),
        &format!("DTSTAMP:{}", moment(now)),
        &format!("DTSTART:{}", moment(occasion.starts_at)),
        &format!("DTEND:{}", moment(end)),
        &format!("SUMMARY:{}", escaped(&occasion.name)),
        &format!("LOCATION:{}", escaped(&occasion.place)),
        "END:VEVENT",
        "END:VCALENDAR",
        "",
    ]
    .join("\r\n")
}

fn escaped(text: &str) -> String {
    text.replace('\\', "\\\\")
        .replace(';', "\\;")
        .replace(',', "\\,")
        .replace('\r', "")
        .replace('\n', "\\n")
}

/// As `20261230T193000Z`.
fn moment(at: i64) -> String {
    let seconds = at.div_euclid(1000);
    let (days, second) = (seconds.div_euclid(86_400), seconds.rem_euclid(86_400));
    // Years are counted from March, so that a leap day is the last of its year.
    let days = days + 719_468;
    let era = days.div_euclid(146_097);
    let day_of_era = days.rem_euclid(146_097);
    let year_of_era =
        (day_of_era - day_of_era / 1460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let shifted = (5 * day_of_year + 2) / 153;
    let day = day_of_year - (153 * shifted + 2) / 5 + 1;
    let month = if shifted < 10 {
        shifted + 3
    } else {
        shifted - 9
    };
    let year = year_of_era + era * 400 + i64::from(month <= 2);
    format!(
        "{year:04}{month:02}{day:02}T{:02}{:02}{:02}Z",
        second / 3600,
        second / 60 % 60,
        second % 60
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn moments_are_written_in_utc() {
        assert_eq!(moment(0), "19700101T000000Z");
        assert_eq!(moment(951_782_400_000), "20000229T000000Z");
        assert_eq!(moment(1_798_745_399_999), "20261231T192959Z");
        assert_eq!(moment(-1000), "19691231T235959Z");
    }

    #[test]
    fn an_event_has_an_end_and_escaped_words() {
        let mut occasion = Occasion {
            id: "7".to_owned(),
            name: "A; B".to_owned(),
            place: "Hall, 1 Road\r\nTown".to_owned(),
            starts_at: 0,
            ends_at: None,
        };
        let file = file_of(&occasion, 0);
        assert!(file.contains("\r\nDTEND:19700101T030000Z\r\nSUMMARY:A\\; B\r\n"));
        assert!(file.contains("LOCATION:Hall\\, 1 Road\\nTown\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n"));
        occasion.ends_at = Some(1000);
        assert!(file_of(&occasion, 0).contains("DTEND:19700101T000001Z"));
    }
}
