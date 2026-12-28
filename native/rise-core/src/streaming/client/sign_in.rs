//! Signing in to a service on its own page. The shell shows the page and hands over what it finds
//! there every second; what that means, and whether the listener has to see the page at all, is
//! decided here.

use std::collections::HashMap;
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use url::Url;

use super::sessions::Session;
use super::{now_ms, Client};
use crate::streaming::apple::link::DEFAULT_STOREFRONT;
use crate::streaming::model::Provider;
use crate::streaming::spotify::account::{plan_of, Plan};
use crate::tasks::lock;

/// The plan is read from what Spotify's page itself loads. Spotify is asked only when the page has
/// not said within this time, and then no sooner than the second one.
const PLAN_FROM_PAGE_MS: i64 = 4_000;
const PLAN_RETRY_MS: i64 = 15_000;
/// How long a page that looks signed in may stay unseen without giving a session, before the
/// listener gets to see why.
const UNSEEN_MS: i64 = 15_000;
/// Spotify's tokens last an hour. Its page does not always say when that is over.
const SPOTIFY_TOKEN_MS: i64 = 50 * 60 * 1000;

/// How the shell opens a service's sign-in page.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SignInPage {
    pub url: &'static str,
    /// To run in every page before the page's own scripts.
    pub script: &'static str,
    /// To run in the page for each [`SignInLook`]. Its answer is a string, or null.
    pub probe: &'static str,
    /// The address whose cookies a look needs.
    pub cookies_of: &'static str,
    /// The sites whose cookies and data to clear for another account.
    pub sites: &'static [&'static str],
}

/// What there is to see on the page.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SignInLook {
    pub url: String,
    /// What the probe answered.
    pub found: Option<String>,
    pub cookies: HashMap<String, String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum SignInStage {
    /// The listener has to do something on the page.
    Page,
    /// Signed in on the page; the session, or the account's plan, is still being read.
    Checking,
    /// The same, and it takes longer than it should.
    PlanUnknown,
    /// A free account, which Spotify does not let play here. It can be left for another.
    NeedsPremium,
    /// The page was signed in from before: the listener is asked whether to use that account.
    AlreadySignedIn,
    SignedIn,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SignInStep {
    pub stage: SignInStage,
    /// Set once the listener is signed in on the page. It is not saved yet.
    pub session: Option<Session>,
}

impl From<SignInStage> for SignInStep {
    fn from(stage: SignInStage) -> Self {
        Self {
            stage,
            session: None,
        }
    }
}

/// What a page's probe found.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
struct Found {
    token: String,
    /// Apple's user token, or Spotify's client token.
    second: String,
    storefront: String,
    /// In Unix milliseconds; 0 when the page does not say.
    expires: i64,
    product: String,
}

const APPLE: SignInPage = SignInPage {
    // Opens Apple's sign-in sheet at once; any other page of the web player opens signed out.
    url: "https://music.apple.com/login",
    script: "",
    probe: "(() => {
    try {
        const kit = window.MusicKit && window.MusicKit.getInstance && window.MusicKit.getInstance();
        return kit ? JSON.stringify({
            token: kit.developerToken || '',
            second: kit.musicUserToken || '',
            storefront: kit.storefrontId || '',
        }) : null;
    } catch {
        return null;
    }
})()",
    cookies_of: "https://music.apple.com",
    sites: &[
        "https://music.apple.com",
        "https://authorize.music.apple.com",
        "https://idmsa.apple.com",
        "https://appleid.apple.com",
    ],
};

const SPOTIFY: SignInPage = SignInPage {
    url: "https://accounts.spotify.com/en/login?continue=https%3A%2F%2Fopen.spotify.com%2F",
    script: include_str!("../spotify/sign_in.js"),
    probe: "(() => {
    try {
        const auth = window.__riseSpotifyAuth || {};
        const found = { token: auth.bearer || '', second: auth.clientToken || '', product: auth.product || '' };
        const element = document.getElementById('session');
        if (!found.token && element && element.textContent) {
            const session = JSON.parse(element.textContent);
            if (session && !session.isAnonymous && session.accessToken) {
                found.token = session.accessToken;
                found.expires = session.accessTokenExpirationTimestampMs || 0;
            }
        }
        return JSON.stringify(found);
    } catch {
        return null;
    }
})()",
    cookies_of: "https://open.spotify.com",
    sites: &[
        "https://open.spotify.com",
        "https://accounts.spotify.com",
        "https://www.spotify.com",
    ],
};

/// A sign-in that is going on.
#[derive(Debug, Default)]
pub(super) struct SignIn {
    /// The listener has seen the page, so a session it gives is one they just signed in to.
    has_shown_page: bool,
    unseen_since: Option<i64>,
    /// As the page has it.
    product: String,
    plan_awaited_since: Option<i64>,
    next_plan_check: i64,
    /// Of a free account.
    refused_token: Option<String>,
}

/// What a look comes to.
#[derive(Debug, PartialEq)]
enum Next {
    Step(SignInStep),
    /// Only Spotify itself can say what plan the account has.
    AskPlan(Session),
}

impl SignIn {
    /// The page is being left, and with it the account it was signed in to.
    fn leave(&mut self) {
        *self = Self {
            next_plan_check: self.next_plan_check,
            refused_token: self.refused_token.take(),
            ..Self::default()
        };
    }

    fn look(&mut self, provider: Provider, look: &SignInLook, now: i64) -> Next {
        let found: Found = look
            .found
            .as_deref()
            .and_then(|found| serde_json::from_str(found).ok())
            .unwrap_or_default();
        let session = match provider {
            Provider::AppleMusic => apple_session(look, found),
            Provider::Spotify => {
                if !found.product.trim().is_empty() {
                    self.product.clone_from(&found.product);
                }
                spotify_session(look, found, now)
            }
        };
        let Some(session) = session else {
            return Next::Step(self.wait(provider, look, now).into());
        };
        if provider == Provider::Spotify {
            if self.refused_token.as_ref() == Some(&session.access_token) {
                return Next::Step(SignInStage::NeedsPremium.into());
            }
            match plan_of(&self.product) {
                Plan::Unknown => {
                    let since = *self.plan_awaited_since.get_or_insert(now);
                    if now - since < PLAN_FROM_PAGE_MS || now < self.next_plan_check {
                        return Next::Step(SignInStage::Checking.into());
                    }
                    self.next_plan_check = now + PLAN_RETRY_MS;
                    return Next::AskPlan(session);
                }
                plan => return Next::Step(self.with_plan(session, plan)),
            }
        }
        Next::Step(self.accept(session))
    }

    fn with_plan(&mut self, session: Session, plan: Plan) -> SignInStep {
        match plan {
            Plan::Premium => self.accept(session),
            Plan::Free => {
                self.refused_token = Some(session.access_token);
                SignInStage::NeedsPremium.into()
            }
            Plan::Unknown => SignInStage::PlanUnknown.into(),
        }
    }

    fn accept(&self, session: Session) -> SignInStep {
        SignInStep {
            // Signing out of the app leaves the page signed in, so the listener is asked before
            // that account is used again.
            stage: if self.has_shown_page {
                SignInStage::SignedIn
            } else {
                SignInStage::AlreadySignedIn
            },
            session: Some(session),
        }
    }

    /// The page stays unseen while it looks signed in, as it only needs a moment to give the
    /// session.
    fn wait(&mut self, provider: Provider, look: &SignInLook, now: i64) -> SignInStage {
        let is_signed_in = match provider {
            Provider::Spotify => is_at(&look.url, "open.spotify.com"),
            // Apple's page signs in without leaving, so it stays in view once it has been shown.
            Provider::AppleMusic => {
                !self.has_shown_page && look.cookies.contains_key("media-user-token")
            }
        };
        if is_signed_in {
            let since = *self.unseen_since.get_or_insert(now);
            if now - since < UNSEEN_MS {
                return SignInStage::Checking;
            }
        } else {
            self.unseen_since = None;
        }
        self.has_shown_page = true;
        SignInStage::Page
    }
}

fn is_at(url: &str, host: &str) -> bool {
    Url::parse(url).is_ok_and(|url| url.host_str() == Some(host))
}

fn filled(text: String) -> Option<String> {
    Some(text).filter(|text| !text.trim().is_empty())
}

fn apple_session(look: &SignInLook, found: Found) -> Option<Session> {
    if !is_at(&look.url, "music.apple.com") {
        return None;
    }
    let user = filled(found.second).or_else(|| look.cookies.get("media-user-token").cloned());
    Some(Session {
        provider: Provider::AppleMusic,
        access_token: filled(found.token)?,
        secondary_token: Some(filled(user?)?),
        storefront: filled(found.storefront).or_else(|| Some(DEFAULT_STOREFRONT.into())),
        expires_at: None,
    })
}

fn spotify_session(look: &SignInLook, found: Found, now: i64) -> Option<Session> {
    // Without this cookie the page has a token too, but it is nobody's.
    if !is_at(&look.url, "open.spotify.com") || !look.cookies.contains_key("sp_dc") {
        return None;
    }
    Some(Session {
        provider: Provider::Spotify,
        access_token: filled(found.token)?,
        secondary_token: Some(filled(found.second)?),
        storefront: None,
        expires_at: Some(if found.expires > 0 {
            found.expires
        } else {
            now + SPOTIFY_TOKEN_MS
        }),
    })
}

impl Client {
    /// Starts a sign-in on a service's page. There is one at a time.
    pub fn begin_sign_in(&self, provider: Provider) -> SignInPage {
        *lock(&self.signing_in) = SignIn::default();
        match provider {
            Provider::AppleMusic => APPLE,
            Provider::Spotify => SPOTIFY,
        }
    }

    /// The page is opened anew, perhaps for another account.
    pub fn leave_sign_in_page(&self) {
        lock(&self.signing_in).leave();
    }

    pub async fn look_at_sign_in(
        self: &Arc<Self>,
        provider: Provider,
        look: &SignInLook,
    ) -> SignInStep {
        let next = lock(&self.signing_in).look(provider, look, now_ms());
        match next {
            Next::Step(step) => step,
            Next::AskPlan(session) => {
                let plan = self.spotify_plan(&session).await;
                lock(&self.signing_in).with_plan(session, plan)
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn look(url: &str, found: &str, cookies: &[&str]) -> SignInLook {
        SignInLook {
            url: url.into(),
            found: Some(found.into()),
            cookies: cookies
                .iter()
                .map(|name| ((*name).into(), "c".into()))
                .collect(),
        }
    }

    fn stage(next: &Next) -> SignInStage {
        match next {
            Next::Step(step) => step.stage,
            Next::AskPlan(_) => panic!("asks for the plan"),
        }
    }

    const WEB_APP: &str = "https://open.spotify.com/";
    const PREMIUM: &str = r#"{"token":"t","second":"c","product":"premium"}"#;

    #[test]
    fn an_apple_sign_in_shows_the_page_until_there_is_a_session() {
        let apple = Provider::AppleMusic;
        let page = "https://music.apple.com/login";
        let mut sign_in = SignIn::default();
        let signed_out = look(page, r#"{"token":"dev"}"#, &[]);
        assert_eq!(
            stage(&sign_in.look(apple, &signed_out, 0)),
            SignInStage::Page
        );
        let next = sign_in.look(
            apple,
            &look(page, r#"{"token":"dev"}"#, &["media-user-token"]),
            1,
        );
        let Next::Step(SignInStep {
            stage: SignInStage::SignedIn,
            session: Some(session),
        }) = next
        else {
            panic!("{next:?}")
        };
        assert_eq!(session.secondary_token.as_deref(), Some("c"));
        assert_eq!(session.storefront.as_deref(), Some("us"));
        // A page on another site says nothing.
        let elsewhere = look("https://example.com", PREMIUM, &["media-user-token"]);
        assert_eq!(
            stage(&SignIn::default().look(apple, &elsewhere, 0)),
            SignInStage::Checking
        );
    }

    #[test]
    fn an_account_from_before_is_not_used_without_asking() {
        let mut sign_in = SignIn::default();
        let next = sign_in.look(
            Provider::Spotify,
            &look(WEB_APP, PREMIUM, &["sp_dc"]),
            1_000,
        );
        let Next::Step(step) = next else {
            panic!("{next:?}")
        };
        assert_eq!(step.stage, SignInStage::AlreadySignedIn);
        let expiry = step.session.and_then(|session| session.expires_at);
        assert_eq!(expiry, Some(1_000 + SPOTIFY_TOKEN_MS));
    }

    #[test]
    fn a_free_account_is_refused_until_there_is_another() {
        let mut sign_in = SignIn::default();
        let free = look(
            WEB_APP,
            r#"{"token":"t","second":"c","product":"free"}"#,
            &["sp_dc"],
        );
        assert_eq!(
            stage(&sign_in.look(Provider::Spotify, &free, 0)),
            SignInStage::NeedsPremium
        );
        sign_in.leave();
        let same = look(WEB_APP, PREMIUM, &["sp_dc"]);
        assert_eq!(
            stage(&sign_in.look(Provider::Spotify, &same, 0)),
            SignInStage::NeedsPremium
        );
        let other = look(
            WEB_APP,
            r#"{"token":"o","second":"c","product":"premium"}"#,
            &["sp_dc"],
        );
        assert_eq!(
            stage(&sign_in.look(Provider::Spotify, &other, 0)),
            SignInStage::AlreadySignedIn
        );
    }

    #[test]
    fn spotify_is_asked_for_the_plan_when_its_page_does_not_say() {
        let mut sign_in = SignIn::default();
        let unknown = look(WEB_APP, r#"{"token":"t","second":"c"}"#, &["sp_dc"]);
        let mut at = |now| sign_in.look(Provider::Spotify, &unknown, now);
        assert_eq!(stage(&at(0)), SignInStage::Checking);
        assert!(matches!(at(4_000), Next::AskPlan(_)));
        assert_eq!(stage(&at(5_000)), SignInStage::Checking);
        assert!(matches!(at(19_000), Next::AskPlan(_)));
    }

    #[test]
    fn a_page_that_gives_no_session_is_shown_in_the_end() {
        let mut sign_in = SignIn::default();
        let nobody = look(WEB_APP, PREMIUM, &[]);
        let mut at = |now| stage(&sign_in.look(Provider::Spotify, &nobody, now));
        assert_eq!(at(0), SignInStage::Checking);
        assert_eq!(at(14_000), SignInStage::Checking);
        assert_eq!(at(15_000), SignInStage::Page);
        let login = look("https://accounts.spotify.com/en/login", "null", &[]);
        assert_eq!(
            stage(&SignIn::default().look(Provider::Spotify, &login, 0)),
            SignInStage::Page
        );
    }
}
