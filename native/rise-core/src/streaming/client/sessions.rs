//! Who is signed in to which streaming service. The tokens are kept in one file, encrypted by the
//! shell. Another process of the app can write it too, so a changed file is read again.

use std::collections::BTreeMap;
use std::fs;
use std::path::PathBuf;
use std::sync::Mutex;
use std::time::SystemTime;

use serde::{Deserialize, Serialize};

use super::net::Shell;
use super::now_ms;
use crate::streaming::model::Provider;
use crate::tasks::lock;
use crate::text::{format_time, time_ms};

/// A sign-in that ends sooner than this is as good as over.
const MARGIN_MS: i64 = 60_000;

/// A sign-in to a streaming service.
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Session {
    pub provider: Provider,
    pub access_token: String,
    /// Apple Music's user token, or Spotify's client token.
    #[serde(default)]
    pub secondary_token: Option<String>,
    /// The country's catalogue an Apple Music account uses.
    #[serde(default)]
    pub storefront: Option<String>,
    /// In Unix milliseconds; `None` when the service did not say.
    #[serde(default)]
    pub expires_at: Option<i64>,
}

// Tokens are secrets, and debug text ends up in logs.
impl std::fmt::Debug for Session {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Session")
            .field("provider", &self.provider)
            .field("storefront", &self.storefront)
            .field("expires_at", &self.expires_at)
            .finish_non_exhaustive()
    }
}

impl Session {
    pub fn is_expired(&self) -> bool {
        self.expires_at
            .is_some_and(|expiry| expiry <= now_ms() + MARGIN_MS)
    }

    /// Whether requests can be made with it.
    pub fn is_usable(&self) -> bool {
        let has_user = self.provider == Provider::Spotify
            || self.secondary_token.as_ref().is_some_and(|t| !t.is_empty());
        !self.access_token.trim().is_empty() && has_user && !self.is_expired()
    }
}

/// A session as the file has it. Released versions read and write these names, and the provider as
/// a number.
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Stored {
    provider: u8,
    access_token: String,
    #[serde(default)]
    secondary_token: Option<String>,
    #[serde(default)]
    storefront: Option<String>,
    #[serde(default)]
    expires_at: Option<String>,
}

impl Stored {
    fn from(session: Session) -> Self {
        Self {
            provider: match session.provider {
                Provider::AppleMusic => 0,
                Provider::Spotify => 1,
            },
            access_token: session.access_token,
            secondary_token: session.secondary_token,
            storefront: session.storefront,
            expires_at: session.expires_at.map(format_time),
        }
    }

    fn into(self, provider: Provider) -> Session {
        Session {
            provider,
            access_token: self.access_token,
            secondary_token: self.secondary_token,
            storefront: self.storefront,
            expires_at: self.expires_at.as_deref().map(time_ms),
        }
    }
}

type All = BTreeMap<String, Stored>;

/// The services in the order in which one is kept when several are signed in to.
const PROVIDERS: [Provider; 2] = [Provider::AppleMusic, Provider::Spotify];

fn name(provider: Provider) -> &'static str {
    match provider {
        Provider::AppleMusic => "AppleMusic",
        Provider::Spotify => "Spotify",
    }
}

/// The saved sign-ins.
pub(super) struct Sessions {
    folder: PathBuf,
    /// What was last read, and when the file it came from was written.
    read: Mutex<Option<(SystemTime, All)>>,
}

impl std::fmt::Debug for Sessions {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Sessions")
            .field("folder", &self.folder)
            .finish_non_exhaustive()
    }
}

impl Sessions {
    pub fn new(folder: PathBuf) -> Self {
        Self {
            folder,
            read: Mutex::default(),
        }
    }

    /// The session of a service; `None` when nobody is signed in, or it has run out.
    pub fn load(&self, provider: Provider, shell: &dyn Shell) -> Option<Session> {
        self.load_any(provider, shell)
            .filter(|session| !session.is_expired())
    }

    /// As [`Self::load`], but a session that has run out is given too.
    pub fn load_any(&self, provider: Provider, shell: &dyn Shell) -> Option<Session> {
        self.all(&mut lock(&self.read), shell)
            .remove(name(provider))
            .map(|stored| stored.into(provider))
    }

    /// Whether somebody signed in, even if the token has run out since and has to be renewed.
    pub fn has_signed_in(&self, provider: Provider, shell: &dyn Shell) -> bool {
        self.all(&mut lock(&self.read), shell)
            .contains_key(name(provider))
    }

    /// The one service that is signed in to.
    pub fn provider(&self, shell: &dyn Shell) -> Option<Provider> {
        let all = self.all(&mut lock(&self.read), shell);
        PROVIDERS.into_iter().find(|p| all.contains_key(name(*p)))
    }

    /// Signs in.
    pub fn save(&self, session: Session, shell: &dyn Shell) {
        let provider = session.provider;
        self.change(shell, |all| {
            all.insert(name(provider).to_owned(), Stored::from(session));
            true
        });
        shell.session_changed(provider);
    }

    /// Replaces a session with a fresher one. The listener is the same, so nobody is told; and
    /// after signing out, it is ignored.
    pub fn renew(&self, session: Session, shell: &dyn Shell) {
        self.change(shell, |all| {
            let place = all.get_mut(name(session.provider));
            place.map(|place| *place = Stored::from(session)).is_some()
        });
    }

    /// Signs out. `false` when nobody was signed in.
    pub fn clear(&self, provider: Provider, shell: &dyn Shell) -> bool {
        let was_signed_in = self.change(shell, |all| all.remove(name(provider)).is_some());
        if was_signed_in {
            shell.session_changed(provider);
        }
        was_signed_in
    }

    /// Keeps one service signed in, and gives the ones it signed out of. Early versions allowed
    /// both at once.
    pub fn keep_one(&self, shell: &dyn Shell) -> Vec<Provider> {
        let mut signed_out = Vec::new();
        let Some(kept) = self.provider(shell) else {
            return signed_out;
        };
        for provider in PROVIDERS {
            if provider != kept && self.has_signed_in(provider, shell) {
                shell.log(&format!(
                    "Signed out of {}: only one streaming service can be signed in at a time.",
                    name(provider)
                ));
                self.clear(provider, shell);
                signed_out.push(provider);
            }
        }
        signed_out
    }

    fn change(&self, shell: &dyn Shell, change: impl FnOnce(&mut All) -> bool) -> bool {
        let mut read = lock(&self.read);
        let mut all = self.all(&mut read, shell);
        let changed = change(&mut all);
        if changed {
            self.write(&mut read, &all, shell);
        }
        changed
    }

    fn file(&self) -> PathBuf {
        self.folder.join("streaming-sessions.bin")
    }

    fn all(&self, read: &mut Option<(SystemTime, All)>, shell: &dyn Shell) -> All {
        // A file that cannot be read (another user's, or damaged) means signing in again.
        self.try_all(read, shell).unwrap_or_else(|error| {
            shell.log(&format!("Could not read streaming sessions: {error}"));
            All::new()
        })
    }

    fn try_all(
        &self,
        read: &mut Option<(SystemTime, All)>,
        shell: &dyn Shell,
    ) -> Result<All, String> {
        let file = self.file();
        if let Ok(written) = fs::metadata(&file).and_then(|data| data.modified()) {
            if let Some((_, all)) = read.as_ref().filter(|(known, _)| *known == written) {
                return Ok(all.clone());
            }
            let secret = fs::read(&file).map_err(|e| e.to_string())?;
            let plain = shell
                .unprotect(&secret)
                .ok_or("it could not be decrypted")?;
            let all: All = serde_json::from_slice(&plain).map_err(|e| e.to_string())?;
            *read = Some((written, all.clone()));
            return Ok(all);
        }
        // Early versions wrote the tokens as they are.
        let plain = self.folder.join("streaming-sessions.json");
        let Ok(text) = fs::read(&plain) else {
            return Ok(All::new());
        };
        let all: All = serde_json::from_slice(&text).map_err(|e| e.to_string())?;
        if self.write(read, &all, shell) {
            fs::remove_file(&plain).map_err(|e| e.to_string())?;
        }
        Ok(all)
    }

    /// Writes aside and moves into place, so the file is never half written.
    fn write(&self, read: &mut Option<(SystemTime, All)>, all: &All, shell: &dyn Shell) -> bool {
        *read = None;
        let file = self.file();
        let aside = file.with_extension("bin.tmp");
        let written = serde_json::to_vec(all)
            .map_err(|e| e.to_string())
            .and_then(|plain| {
                shell
                    .protect(&plain)
                    .ok_or_else(|| "it could not be encrypted".to_owned())
            })
            .and_then(|secret| {
                fs::create_dir_all(&self.folder)
                    .and_then(|()| fs::write(&aside, secret))
                    .and_then(|()| fs::rename(&aside, &file))
                    .map_err(|e| e.to_string())
            });
        if let Err(error) = &written {
            shell.log(&format!("Could not save streaming sessions: {error}"));
        }
        written.is_ok()
    }
}
