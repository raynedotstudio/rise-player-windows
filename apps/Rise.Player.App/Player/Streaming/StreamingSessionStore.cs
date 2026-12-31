using System;
using System.Collections.Generic;
using Rise.App.Player.Services;
using Rise.Library.Native;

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

    /// <summary>The services the listener is signed in to, with the one they want first in front.</summary>
    internal static IReadOnlyList<StreamingProvider> SignedIn => StreamingShell.Client.SignedInProviders;

    /// <summary>The service that is used where there is only room for one, or null.</summary>
    internal static StreamingProvider? First => SignedIn is [var first, ..] ? first : null;

    /// <summary>Call once at startup.</summary>
    internal static void Start()
    {
        PutChosenFirst();
        PlayerSettingsStore.Instance.Changed += key =>
        {
            if (key == SettingKey.StreamingFirstService) PutChosenFirst();
        };
        StreamingShell.Client.KeepSetUp();
    }

    // Automatic is none of them.
    private static void PutChosenFirst() => StreamingShell.Client.PutFirst(
        Enum.TryParse<StreamingProvider>(PlayerSettingsStore.Instance.Choice(SettingKey.StreamingFirstService), out var chosen) ? chosen : null);

    /// <summary>True when the user signed in, even if the saved token has since expired and needs refreshing.</summary>
    internal static bool HasSignedIn(StreamingProvider provider) => StreamingShell.Client.HasSignedIn(provider);

    /// <summary>
    /// Replaces a signed-in session's tokens with fresher ones, without raising <see cref="SessionChanged"/>: the user
    /// is still the same, so nothing needs to reload. Ignored after a sign-out.
    /// </summary>
    internal static void Refresh(StreamingSession session) => StreamingShell.Client.Renew(session);

    internal static void Clear(StreamingProvider provider) => StreamingShell.Client.SignOut(provider);
}
