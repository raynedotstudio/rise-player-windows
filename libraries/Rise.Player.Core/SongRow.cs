using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A row of a list of songs. <paramref name="Elsewhere"/> is where else the library has the song.</summary>
internal sealed record SongRow(string[] Paths, string[] Elsewhere, string Title, string Artist)
{
    /// <summary>Whether this is the song that plays, from wherever that is.</summary>
    internal bool IsPlaying(SongPlaying song) =>
        Ask("playback.isRowOf", With("row", this, Json.SongRow).Add("song", song, Json.SongPlaying), Json.Boolean);
}

internal sealed record SongPlaying(string Path, string Title, string Artist);

internal sealed record SongIds(string? SpotifyId, string? AppleMusicId);

internal static class SongPages
{
    /// <summary>
    /// The page of each song of the album or playlist at <paramref name="page"/>, so that its menu acts on that song alone.
    /// Null for one that has none.
    /// </summary>
    internal static string?[] Of(IEnumerable<MusicTrack> songs, string page) =>
        Ask("streaming.songPages", With("page", page)
            .Add("songs", songs.Select(song => new SongIds(song.SpotifyId, song.AppleMusicId)).ToArray(), Json.SongIdsArray), Json.StringArray)!;
}
