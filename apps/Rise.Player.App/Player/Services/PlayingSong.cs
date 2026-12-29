using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player.Services;

/// <summary>Which song plays, for the lists that mark it. Used on the UI thread only.</summary>
internal static class PlayingSong
{
    private static QueueItem? item;

    internal static bool IsPlaying { get; private set; }

    /// <summary>Raised when another song plays, and when one is paused or goes on.</summary>
    internal static event Action? Changed;

    internal static void Set(QueueItem? song, bool isPlaying)
    {
        if (ReferenceEquals(item, song) && IsPlaying == isPlaying) return;
        (item, IsPlaying) = (song, isPlaying);
        Changed?.Invoke();
    }

    /// <summary>
    /// Whether this is the song, from wherever it plays. A song on a service's own page carries its link, and can play
    /// from another place that has it too, so it is also known by its name.
    /// </summary>
    internal static bool Is(LibraryHubEntry entry)
    {
        if (item is not { } song || entry.Paths.Count == 0) return false;
        if (Has(entry.Paths, song.Path) || Has(entry.Elsewhere, song.Path)) return true;
        if (!entry.Paths[0].StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        return (StreamingItemRef.TryParse(entry.Paths[0], out var link) && link.QueuePath == song.Path)
            || new SongTraits(entry.Paths[0], entry.Title, entry.Artist).SongKey == new SongTraits(song.Path, song.Title, song.Artist).SongKey;
    }

    private static bool Has(IReadOnlyList<string> paths, string path) => paths.Any(one => string.Equals(one, path, StringComparison.OrdinalIgnoreCase));
}
