using System;
using System.Linq;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Which songs the library pages show while a streaming library is among them.</summary>
public enum LibrarySourceFilter
{
    All,
    /// <summary>Only files on this device.</summary>
    Local,
    /// <summary>What was kept for the one service there could be, whichever that was.</summary>
    Streaming,
    AppleMusic,
    Spotify,
}

/// <summary>
/// The library pages' source filter, shared by every page and kept between sessions. It applies only while a
/// streaming library has songs; otherwise every page shows everything.
/// </summary>
internal static class LibrarySourceFilterStore
{
    private static LibrarySourceFilter current = PlayerSettingsStore.Instance.LibrarySourceFilter;

    /// <summary>Raised on the UI thread after the filter changes, so every library page re-reads.</summary>
    internal static event EventHandler? Changed;

    internal static LibrarySourceFilter Current => current;

    /// <summary>The filter in force: <see cref="Current"/> while what it asks for is in the library, otherwise all.</summary>
    internal static LibrarySourceFilter Effective
    {
        get
        {
            if (current == LibrarySourceFilter.All) return current;
            var providers = StreamingLibraryStore.Providers;
            return current switch
            {
                _ when providers.Count == 0 => LibrarySourceFilter.All,
                LibrarySourceFilter.Local => current,
                LibrarySourceFilter.Streaming => Of(providers[0]),
                _ => providers.Any(provider => Of(provider) == current) ? current : LibrarySourceFilter.All,
            };
        }
    }

    internal static LibrarySourceFilter Of(StreamingProvider provider) =>
        provider == StreamingProvider.Spotify ? LibrarySourceFilter.Spotify : LibrarySourceFilter.AppleMusic;

    internal static void Set(LibrarySourceFilter filter)
    {
        if (filter == current) return;
        current = filter;
        PlayerSettingsStore.Instance.LibrarySourceFilter = filter;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The scope that shows only the filtered songs, or null to show everything.</summary>
    internal static HubScope? Scope => Effective switch
    {
        LibrarySourceFilter.Local => new HubScope(Source: HubSource.Local),
        LibrarySourceFilter.AppleMusic => new HubScope(Source: HubSource.AppleMusic),
        LibrarySourceFilter.Spotify => new HubScope(Source: HubSource.Spotify),
        _ => null,
    };
}
