use std::path::PathBuf;

/// The error type for every fallible `rise-core` operation.
///
/// Variants are coarse on purpose: each maps 1:1 onto a status code at the FFI boundary, so a
/// platform UI can choose a message by kind while the `Display` text carries the detail for logs.
#[derive(Debug, thiserror::Error)]
pub enum CoreError {
    #[error("invalid argument: {0}")]
    InvalidArgument(String),

    #[error("not found: {}", .0.display())]
    NotFound(PathBuf),

    #[error("unsupported: {0}")]
    Unsupported(String),

    #[error("could not parse {what}: {detail}")]
    Parse { what: &'static str, detail: String },

    #[error("I/O error on {}: {source}", path.display())]
    Io {
        path: PathBuf,
        #[source]
        source: std::io::Error,
    },

    /// Something that is not accepted, in words for the listener.
    #[error("{0}")]
    Refused(String),

    #[error("library database error: {0}")]
    Database(#[from] rusqlite::Error),

    #[error("metadata error: {0}")]
    Metadata(String),
}

impl CoreError {
    /// Wraps an I/O error with the path it happened on.
    pub fn io(path: impl Into<PathBuf>, source: std::io::Error) -> Self {
        let path = path.into();
        if source.kind() == std::io::ErrorKind::NotFound {
            Self::NotFound(path)
        } else {
            Self::Io { path, source }
        }
    }

    pub fn parse(what: &'static str, detail: &impl ToString) -> Self {
        Self::Parse {
            what,
            detail: detail.to_string(),
        }
    }
}

pub type CoreResult<T> = Result<T, CoreError>;
