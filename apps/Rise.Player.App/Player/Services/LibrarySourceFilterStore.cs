using System;
using System.Collections.Generic;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Which songs the library pages show while the fused library is on.</summary>
public enum LibrarySourceFilter
{
    All,
    /// <summary>Only files on this device.</summary>
    Local,
    /// <summary>Only songs in the streaming service's library.</summary>
    Streaming,
}

/// <summary>
/// The library pages' source filter, shared by every page and kept between sessions. It applies only while the
/// fused library has songs; otherwise every page shows everything.
/// </summary>
internal static class LibrarySourceFilterStore
{
    private static LibrarySourceFilter current = PlayerSettings.LoadLibrarySourceFilter();

    /// <summary>Raised on the UI thread after the filter changes, so every library page re-reads.</summary>
    internal static event EventHandler? Changed;

    internal static LibrarySourceFilter Current => current;

    /// <summary>The filter in force: <see cref="Current"/> while the fused library has songs, otherwise all.</summary>
    internal static LibrarySourceFilter Effective =>
        StreamingLibraryStore.ActiveProvider is null ? LibrarySourceFilter.All : current;

    internal static void Set(LibrarySourceFilter filter)
    {
        if (filter == current) return;
        current = filter;
        PlayerSettings.SaveLibrarySourceFilter(filter);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The scope that shows only the filtered songs, or null to show everything.</summary>
    internal static HubScope? ScopeFor(IEnumerable<string> localPaths) => Effective switch
    {
        LibrarySourceFilter.Local => new HubScope(Paths: new List<string>(localPaths)),
        LibrarySourceFilter.Streaming => new HubScope(Paths: StreamingLibraryStore.ActivePaths),
        _ => null,
    };
}
