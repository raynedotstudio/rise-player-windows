//! How the visualiser is to look, as the visualiser extension has set it. That is kept, since it is set
//! before there is a visualiser to set it on, and each one made later starts with it.

use serde_json::{Map, Value};

use super::presets::id_of;

#[derive(Debug, Default)]
pub struct Look(Map<String, Value>);

impl Look {
    /// Takes what has changed; the rest stays.
    pub fn change(&mut self, changes: Map<String, Value>) {
        // "reload" asks for something to be done once.
        let lasting = changes.into_iter().filter(|(name, _)| name != "reload");
        self.0.extend(lasting);
    }

    /// All of it, as the changes to make to a new visualiser.
    pub fn all(&self) -> &Map<String, Value> {
        &self.0
    }

    /// The id of the preset that is drawn, as far as it can be told from its file.
    pub fn preset(&self) -> String {
        id_of(self.0.get("preset").and_then(Value::as_str).unwrap_or(""))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn what_is_set_stays_but_for_what_is_done_once() {
        let mut look = Look::default();
        assert_eq!(look.preset(), "Magnetosphere");
        for changes in [
            json!({"preset": "a/One.milk", "usePalette": true, "reload": true}),
            json!({"preset": "a/Two.milk"}),
        ] {
            look.change(serde_json::from_value(changes).expect("changes"));
        }
        let all = json!({"preset": "a/Two.milk", "usePalette": true});
        assert_eq!(Value::from(look.all().clone()), all);
        assert_eq!(look.preset(), "Two.milk");
    }
}
