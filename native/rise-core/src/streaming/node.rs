//! Lenient reading of service responses: whatever is missing or of another type reads as empty.

use serde_json::Value;

use crate::error::{CoreError, CoreResult};

/// Parses a whole response.
pub(crate) fn parse(json: &[u8]) -> CoreResult<Value> {
    serde_json::from_slice(json).map_err(|e| CoreError::parse("service response", &e))
}

/// Reads a response that may be unreadable, which gives the default.
pub(crate) fn read_or_default<T: Default>(json: &[u8], read: impl FnOnce(Node<'_>) -> T) -> T {
    parse(json).map_or_else(|_| T::default(), |root| read(Node::of(&root)))
}

/// A place in a response that may not be there.
#[derive(Debug, Clone, Copy)]
pub(crate) struct Node<'a>(Option<&'a Value>);

impl<'a> Node<'a> {
    pub fn of(value: &'a Value) -> Self {
        Self(Some(value))
    }

    fn get(self, name: &str) -> Option<&'a Value> {
        self.0?.as_object()?.get(name)
    }

    pub fn is_object(self) -> bool {
        self.0.is_some_and(Value::is_object)
    }

    /// This node, or `None` when it is not an object.
    pub fn present(self) -> Option<Self> {
        self.is_object().then_some(self)
    }

    /// The object of this name.
    pub fn object(self, name: &str) -> Self {
        Self(self.get(name).filter(|value| value.is_object()))
    }

    /// The object at the end of a path of names.
    pub fn path(self, names: &[&str]) -> Self {
        names.iter().fold(self, |node, name| node.object(name))
    }

    pub fn has(self, name: &str) -> bool {
        self.get(name).is_some()
    }

    pub fn text(self, name: &str) -> &'a str {
        self.get(name).and_then(Value::as_str).unwrap_or("")
    }

    /// A text that is there and not blank.
    pub fn filled(self, name: &str) -> Option<&'a str> {
        crate::text::filled(self.text(name))
    }

    /// A whole number that fits 32 bits; 0 otherwise.
    pub fn int(self, name: &str) -> i32 {
        self.long(name)
            .and_then(|n| i32::try_from(n).ok())
            .unwrap_or(0)
    }

    /// As [`Self::int`], with negative numbers read as 0.
    pub fn count(self, name: &str) -> i32 {
        self.int(name).max(0)
    }

    pub fn long(self, name: &str) -> Option<i64> {
        self.get(name)?.as_i64()
    }

    pub fn number(self, name: &str) -> Option<f64> {
        self.get(name)?.as_f64()
    }

    /// A length or position in milliseconds, rounded and never negative.
    pub fn millis(self, name: &str) -> i64 {
        self.get(name)
            .and_then(Value::as_f64)
            .map_or(0, |ms| ms.round_ties_even().max(0.0) as i64)
    }

    pub fn is_true(self, name: &str) -> bool {
        self.get(name).and_then(Value::as_bool) == Some(true)
    }

    pub fn is_false(self, name: &str) -> bool {
        self.get(name).and_then(Value::as_bool) == Some(false)
    }

    pub fn list(self, name: &str) -> impl Iterator<Item = Node<'a>> {
        self.get(name)
            .and_then(Value::as_array)
            .map_or(&[][..], Vec::as_slice)
            .iter()
            .map(Node::of)
    }

    pub fn first(self, name: &str) -> Self {
        self.list(name).next().unwrap_or(Self(None))
    }

    pub fn as_text(self) -> Option<&'a str> {
        self.0?.as_str()
    }

    /// The members of an object, in the order the response wrote them.
    pub fn members(self) -> impl Iterator<Item = (&'a str, Node<'a>)> {
        self.0
            .and_then(Value::as_object)
            .into_iter()
            .flatten()
            .map(|(name, value)| (name.as_str(), Node::of(value)))
    }

    /// The elements of an array.
    pub fn elements(self) -> impl Iterator<Item = Node<'a>> {
        self.0
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
            .map(Node::of)
    }
}
