using System;
using System.IO;
using System.Linq;

namespace Rise.App.Player.Playlists;

public enum PlaylistFormat
{
    M3u,
    M3u8,
    Pls,
    Xspf,
}

public static class PlaylistFormats
{
    public static readonly string[] Extensions = [".m3u", ".m3u8", ".pls", ".xspf"];

    public static PlaylistFormat? FromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".m3u" => PlaylistFormat.M3u,
        ".m3u8" => PlaylistFormat.M3u8,
        ".pls" => PlaylistFormat.Pls,
        ".xspf" => PlaylistFormat.Xspf,
        _ => null,
    };
}
