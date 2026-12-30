using System;
using System.Collections.Generic;
using System.IO;

namespace Rise.App.Player.Services;

/// <summary>The app's saved playlists.</summary>
internal static class PlaylistStore
{
    internal static SavedPlaylists Instance { get; } =
        new(PlayerSettingsStore.File, Path.Combine(AppFolders.Here.State, "Playlists"));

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
