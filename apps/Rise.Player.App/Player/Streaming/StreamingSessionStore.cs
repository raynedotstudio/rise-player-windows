using System;

namespace Rise.App.Player;

/// <summary>
/// Who is signed in to the streaming services. The tokens are kept in one file, which the settings window, another
/// process, can change too. Reading it can mean decrypting it, so ask off the UI thread where there is a choice.
/// </summary>
internal static class StreamingSessionStore
{
    internal static event EventHandler<StreamingProvider>? SessionChanged
    {
        add => StreamingShell.Client.SessionChanged += value;
        remove => StreamingShell.Client.SessionChanged -= value;
    }

    internal static bool IsSignedIn(StreamingProvider provider) => Load(provider) is not null;

    internal static StreamingSession? Load(StreamingProvider provider) => StreamingShell.Client.Session(provider);

    internal static void Save(StreamingSession session) => StreamingShell.Client.SignIn(session);

    /// <summary>
    /// The one streaming service the user is signed in to, or null. Rise uses one service at a time, so signing in
    /// to another first needs a sign-out.
    /// </summary>
    internal static StreamingProvider? SignedInProvider => StreamingShell.Client.SignedInProvider;

    /// <summary>
    /// Keeps one streaming service signed in. Earlier versions allowed both at once; Apple Music is kept, as the
    /// service listed first.
    /// </summary>
    internal static void EnforceSingleProvider()
    {
        StreamingShell.Client.KeepOneService();
        StreamingShell.Client.KeepSetUp();
    }

    /// <summary>True when the user signed in, even if the saved token has since expired and needs refreshing.</summary>
    internal static bool HasSignedIn(StreamingProvider provider) => StreamingShell.Client.HasSignedIn(provider);

    /// <summary>
    /// Replaces a signed-in session's tokens with fresher ones, without raising <see cref="SessionChanged"/>: the user
    /// is still the same, so nothing needs to reload. Ignored after a sign-out.
    /// </summary>
    internal static void Refresh(StreamingSession session) => StreamingShell.Client.Renew(session);

    internal static void Clear(StreamingProvider provider) => StreamingShell.Client.SignOut(provider);
}
