using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Which streaming services the Explore page shows: the setting's, until another is chosen on the page. The icon of the
/// page goes by it, so it is known before the page is opened. Used on the UI thread only.
/// </summary>
internal static class ExploreSource
{
    private static StreamingProvider[] signedIn = [];
    private static StreamingProvider[] shown = [];
    // Null for all of them.
    private static StreamingProvider? chosen;

    /// <summary>Raised when other services are shown or signed in to.</summary>
    internal static event Action? Changed;

    /// <summary>The services signed in to, with the one the listener wants first in front.</summary>
    internal static IReadOnlyList<StreamingProvider> SignedIn => signedIn;

    /// <summary>Those shown. More than one are shown as one page.</summary>
    internal static IReadOnlyList<StreamingProvider> Shown => shown;

    /// <summary>Call once at startup.</summary>
    internal static void Start(IUiDispatcher dispatcher)
    {
        chosen = FromSettings();
        StreamingSessionStore.SessionChanged += (_, _) => dispatcher.Enqueue(() => _ = ReadAsync());
        PlayerSettingsStore.Instance.Changed += key =>
        {
            if (key is not (SettingKey.StreamingExplore or SettingKey.StreamingFirstService)) return;
            dispatcher.Enqueue(() =>
            {
                if (key == SettingKey.StreamingExplore) chosen = FromSettings();
                _ = ReadAsync();
            });
        };
        _ = ReadAsync();
    }

    /// <summary>Shows one of the services signed in to, or all of them for null, until the app closes or the setting changes.</summary>
    internal static void Show(StreamingProvider? provider)
    {
        chosen = provider;
        Use(signedIn);
    }

    /// <summary>Finds out who is signed in to.</summary>
    internal static async Task ReadAsync()
    {
        try
        {
            // The sessions are read from disk.
            Use(await Task.Run(() => StreamingSessionStore.SignedIn.ToArray()));
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"Could not tell which services Explore shows: {ex.Message}"); }
    }

    private static StreamingProvider? FromSettings() =>
        Enum.TryParse<StreamingProvider>(PlayerSettingsStore.Instance.Choice(SettingKey.StreamingExplore), out var one) ? one : null;

    private static void Use(StreamingProvider[] services)
    {
        var wanted = StreamingCards.ServicesToShow(chosen, services);
        if (wanted.SequenceEqual(shown) && services.SequenceEqual(signedIn)) return;
        signedIn = services;
        shown = wanted;
        Changed?.Invoke();
    }
}
