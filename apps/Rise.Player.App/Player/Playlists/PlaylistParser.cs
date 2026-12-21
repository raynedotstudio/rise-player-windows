using System;
using System.Collections.Generic;
using System.IO;
using Rise.Library.Native;

namespace Rise.App.Player.Playlists;

// Reads M3U, M3U8, PLS and XSPF files through the shared core, which resolves relative entries against the
// playlist's folder and drops entries that cannot be played.
public static class PlaylistParser
{
    /// <exception cref="NotSupportedException">The extension is not a playlist format.</exception>
    /// <exception cref="FileNotFoundException">The playlist lists tracks but none of them exist.</exception>
    public static IReadOnlyList<string> Parse(string playlistPath) => Read(playlistPath).Entries;

    // The description stored in an XSPF annotation. Other formats don't carry one.
    public static string? TryReadDescription(string playlistPath)
    {
        try { return Read(playlistPath).Description; }
        catch (Exception) { return null; }
    }

    private static PlaylistFile Read(string playlistPath)
    {
        try
        {
            return RisePlaylists.Read(playlistPath);
        }
        catch (RiseCoreException ex) when (ex.Status == RiseStatus.Unsupported)
        {
            throw new NotSupportedException("Unsupported playlist format.", ex);
        }
        catch (RiseCoreException ex) when (ex.Status == RiseStatus.NotFound && File.Exists(playlistPath))
        {
            // Entries were listed but none could be opened, so the playlist would look empty without explanation.
            throw new FileNotFoundException("None of the tracks in this playlist could be found.", playlistPath, ex);
        }
    }
}
