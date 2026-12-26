using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// The songs an item of a menu stands for: its files, or those of the song, album, playlist or music video on a
/// streaming service that it links to.
/// </summary>
internal static class EntrySongs
{
    private const int ResolvedAtOnce = 3;

    // The songs of the links asked about so far, so that a menu can offer to take back what was said. Used on the UI
    // thread only.
    private static readonly Dictionary<string, IReadOnlyList<PlaylistSong>> OfLinks = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether playlists can have these. An artist is not a list of songs, and a station never ends and is named after
    /// the song that is on.
    /// </summary>
    internal static bool CanKeep(IReadOnlyList<string> paths) => paths.Count > 0 && paths.All(path =>
        MediaSource.Allows(path, MediaActions.AddToPlaylist) && !AppleMusicTrackUri.TryGetStationId(path, out _) &&
        (!StreamingService.Instance.IsCollectionLink(path) || IsServiceMusic(path)));

    /// <summary>A link to a song, album, playlist or music video.</summary>
    internal static bool IsServiceMusic(string path) =>
        StreamingItemRef.TryParse(path, out var item) ? item.Kind != StreamingRefKind.Artist
        : AppleMusicLink.TryParse(path, out var link) ? link.Kind is AppleMusicLinkKind.Playlist or AppleMusicLinkKind.MusicVideo
        : SpotifyLinkParser.IsSpotifyUrl(path);

    /// <summary>The songs as far as they are known without asking a service; null when it has to be asked.</summary>
    internal static IReadOnlyList<PlaylistSong>? Known(LibraryHubEntry entry, IContentHubHost host)
    {
        if (OfLinks.TryGetValue(KeyOf(entry), out var asked)) return asked;
        var paths = new List<string>(entry.Paths.Count);
        foreach (var path in entry.Paths)
        {
            if (StreamingItemRef.TryParse(path, out var item) && item.QueuePath is { } song) paths.Add(song);
            else if (IsServiceMusic(path)) return null;
            else paths.Add(path);
        }
        var rows = LibraryHubEntries.FromPaths(host.HubCatalog, paths);
        return rows.Select((row, i) =>
        {
            // Only the library's own rows have a date; the others are named after the file.
            if (row.Modified != default) return From(paths[i], row);
            var named = paths.Count == 1 ? entry : row;
            return StreamingShell.Client.TrackDetails(paths[i]) is { } details
                ? From(paths[i], details) is var song && song.ArtworkUrl is null ? song with { ArtworkUrl = named.ArtworkUrl } : song
                : From(paths[i], named);
        }).ToArray();
    }

    /// <summary>
    /// Asks the service when it has to. Null when there are none, after saying why. Without <paramref name="all"/>, music
    /// videos and songs that would have to be looked for elsewhere are left out.
    /// </summary>
    internal static async Task<IReadOnlyList<PlaylistSong>?> OfAsync(LibraryHubEntry entry, IContentHubHost host, bool all)
    {
        if (Known(entry, host) is { } known)
        {
            // A link that has not been played yet is still called after its address.
            if (known is [var only] && MediaSource.IsYouTube(only.Path) && StreamingShell.Client.TrackDetails(only.Path) is null &&
                await DetailsOfAsync(only.Path) is { } details)
                return [From(only.Path, details)];
            return known.Count > 0 ? known : null;
        }

        var tracks = new List<MusicTrack>();
        foreach (var link in entry.Paths)
        {
            // Its card says all there is to know about a video.
            if (entry.IsVideo && entry.Paths.Count == 1)
            {
                tracks.Add(new MusicTrack(entry.Title, entry.Artist, entry.Album, entry.ArtworkUrl, PreviewUrl: null, entry.Duration) { IsVideo = true });
                break;
            }
            var collection = await StreamingService.Instance.ResolveCollectionAsync(link);
            if (collection.Error is { } error)
            {
                host.ShowStatusNotice(error);
                return null;
            }
            tracks.AddRange(collection.Tracks);
        }

        var songs = new List<PlaylistSong>(tracks.Count);
        foreach (var some in tracks.Chunk(ResolvedAtOnce))
        {
            var paths = await Task.WhenAll(some.Select(track => track.IsVideo || PathOf(track) is null
                ? all ? FindAsync(track) : Task.FromResult<string?>(null)
                : Task.FromResult(PathOf(track))));
            foreach (var (track, path) in some.Zip(paths))
                if (path is not null)
                    songs.Add(new PlaylistSong(path, track.Title, track.Artist, track.Album, track.ArtworkUrl, (long)track.Duration.TotalMilliseconds));
        }
        if (songs.Count == 0)
        {
            if (tracks.Any(track => track.IsVideo))
                host.ShowStatusNotice(Strings.Get(StreamingService.Instance.IsYouTubeResolverAvailable ? "Playlists_VideoNotFound" : "Vm_MusicVideo_NeedsYtDlp.Text"));
            return null;
        }
        // What was left out is not to be left out of a playlist later.
        if (all || songs.Count == tracks.Count) OfLinks[KeyOf(entry)] = songs;
        return songs;
    }

    /// <summary>Adds the songs to a playlist, and says so.</summary>
    internal static async Task AddToAsync(SavedPlaylist playlist, LibraryHubEntry entry, IContentHubHost host)
    {
        if (await OfAsync(entry, host, all: true) is { } songs && await host.AddToPlaylistAsync(playlist, songs))
            host.ShowStatusNotice(Strings.Format("Playlists_Added", playlist.Name), Icons.Playlist);
    }

    internal static PlaylistSong From(string path, RemoteTrackInfo details) =>
        new(path, details.Title, details.Artist, details.Album, details.ArtworkUrl, (long)details.Duration.TotalMilliseconds);

    private static PlaylistSong From(string path, LibraryHubEntry row) =>
        new(path, row.Title, row.Artist, row.Album, row.ArtworkUrl, (long)row.Duration.TotalMilliseconds);

    private static string KeyOf(LibraryHubEntry entry) => string.Join('\n', entry.Paths);

    private static string? PathOf(MusicTrack track) =>
        track.LibraryPath
        ?? (AppleMusicTrackUri.IsSongId(track.AppleMusicId) ? AppleMusicTrackUri.Create(track.AppleMusicId!) : null)
        ?? (SpotifyTrackUri.IsTrackId(track.SpotifyId) ? SpotifyTrackUri.Create(track.SpotifyId!) : null);

    // Where it plays in full; a playlist has no use for a preview.
    private static async Task<string?> FindAsync(MusicTrack track)
    {
        try
        {
            var path = await StreamingService.Instance.ResolvePlayableUrlAsync(track);
            return path == track.PreviewUrl ? null : path;
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Could not find a song for a playlist: {ex.Message}");
            return null;
        }
    }

    private static async Task<RemoteTrackInfo?> DetailsOfAsync(string path)
    {
        try { return await StreamingService.Instance.GetMetadataAsync(path); }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Could not read what a link is called: {ex.Message}");
            return null;
        }
    }
}
