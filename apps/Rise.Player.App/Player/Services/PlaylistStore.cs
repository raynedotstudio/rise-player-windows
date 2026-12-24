using System;
using System.Collections.Generic;
using System.IO;
using Windows.Storage;

namespace Rise.App.Player.Services;

/// <summary>The app's saved playlists.</summary>
internal static class PlaylistStore
{
    internal static SavedPlaylists Instance { get; } =
        new(PlayerSettingsStore.File, Path.Combine(ApplicationData.Current.LocalFolder.Path, "Playlists"));

    /// <summary>The list, or nothing when it cannot be read.</summary>
    internal static IReadOnlyList<SavedPlaylist> Load()
    {
        try
        {
            return Instance.All();
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not load playlists: {ex}");
            return [];
        }
    }
}
