using System;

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

    /// <summary>Whether this is the song, from wherever it plays.</summary>
    internal static bool Is(LibraryHubEntry entry) => item is { } song && entry.Paths.Count > 0 &&
        new SongRow([.. entry.Paths], [.. entry.Elsewhere], entry.Title, entry.Artist).IsPlaying(new SongPlaying(song.Path, song.Title, song.Artist));
}
