using System;
using System.Collections.Generic;
using Rise.Library.Native;

namespace Rise.App.Player.Playlists;

// Writes a playlist file in the format given by its extension, through the shared core. The file is replaced
// atomically, so a failed write never leaves a truncated playlist.
public static class PlaylistWriter
{
    /// <exception cref="NotSupportedException">The extension is not a playlist format.</exception>
    public static void Write(string playlistPath, IReadOnlyList<string> entries, string? description = null)
    {
        try
        {
            RisePlaylists.Write(playlistPath, entries, description);
        }
        catch (RiseCoreException ex) when (ex.Status == RiseStatus.Unsupported)
        {
            throw new NotSupportedException("Unsupported playlist format.", ex);
        }
    }
}
