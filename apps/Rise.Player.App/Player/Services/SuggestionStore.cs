using System;
using System.Collections.Generic;
using System.Text.Json;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Which songs Smart queue holds back.</summary>
internal static class SuggestionStore
{
    /// <summary>How often the songs are suggested, or null when that is not the same for all of them.</summary>
    internal static Suggest? SaidOf(IEnumerable<NamedSong> songs) => Try(() => PlayerSettingsStore.File.SaidOf(songs), null);

    /// <exception cref="RiseCoreException">It could not be kept. The message can be shown.</exception>
    internal static void Set(IEnumerable<NamedSong> songs, Suggest suggest) => PlayerSettingsStore.File.SetSuggest(songs, suggest);

    internal static HeldBack Count => Try(PlayerSettingsStore.File.HeldBack, new HeldBack(0, 0));

    internal static void Clear() => PlayerSettingsStore.File.ClearSuggestions();

    /// <summary>What to suggest more, less and never. Not for the UI thread.</summary>
    internal static JsonElement Taste(RiseHubCatalog? catalog) => PlayerSettingsStore.File.Taste(FavouritesStore.Names(catalog));

    private static T Try<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (RiseCoreException ex)
        {
            AppLog.Append("settings.log", $"Could not read the suggestions: {ex}");
            return fallback;
        }
    }
}
