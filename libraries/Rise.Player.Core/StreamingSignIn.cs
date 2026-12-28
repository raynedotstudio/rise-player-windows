namespace Rise.App.Player;

/// <summary>How to open a service's sign-in page.</summary>
/// <param name="Script">To run in every page before the page's own scripts; empty when there is none.</param>
/// <param name="Probe">To run in the page for each look. Its answer is a string, or null.</param>
/// <param name="CookiesOf">The address whose cookies a look needs.</param>
/// <param name="Sites">The sites whose cookies and data to clear for another account.</param>
public sealed record StreamingSignInPage(string Url, string Script, string Probe, string CookiesOf, string[] Sites);

/// <summary>What there is to see on a sign-in page.</summary>
/// <param name="Found">What the page's probe answered.</param>
public sealed record StreamingSignInLook(string Url, string? Found, Dictionary<string, string> Cookies);

/// <summary>How far a sign-in has got.</summary>
/// <param name="Session">Set once the listener is signed in on the page. It is not saved yet.</param>
public sealed record StreamingSignInStep(StreamingSignInStep.StageName Stage, StreamingSession? Session)
{
    public enum StageName
    {
        /// <summary>The listener has to do something on the page.</summary>
        Page,
        /// <summary>Signed in on the page; the session, or the account's plan, is still being read.</summary>
        Checking,
        /// <summary>The same, and it takes longer than it should.</summary>
        PlanUnknown,
        /// <summary>A free account, which Spotify does not let play here.</summary>
        NeedsPremium,
        /// <summary>The page was signed in from before: the listener is asked whether to use that account.</summary>
        AlreadySignedIn,
        SignedIn,
    }
}
