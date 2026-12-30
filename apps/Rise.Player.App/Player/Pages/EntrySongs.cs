using System.Collections.Generic;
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
    /// <summary>
    /// Whether playlists can have these. An artist is not a list of songs, and a station never ends and is named after
    /// the song that is on.
    /// </summary>
    internal static bool CanKeep(IReadOnlyList<string> paths) => paths.Count > 0 && LibraryPages.CanKeep(paths);

    /// <summary>The songs as far as they are known without asking a service; null when it has to be asked.</summary>
    internal static IReadOnlyList<PlaylistSong>? Known(LibraryHubEntry entry, IContentHubHost host) =>
        StreamingShell.Client.KnownSongs(host.HubCatalog, Said(entry));

    /// <summary>
    /// Asks the service when it has to. Null when there are none, after saying why. Without <paramref name="all"/>, music
    /// videos and songs that would have to be looked for elsewhere are left out.
    /// </summary>
    internal static async Task<IReadOnlyList<PlaylistSong>?> OfAsync(LibraryHubEntry entry, IContentHubHost host, bool all)
    {
        var found = await StreamingShell.Client.SongsOfAsync(host.HubCatalog, Said(entry), all);
        if (found.Problem is { } problem) host.ShowStatusNotice(Describe(problem));
        return found.Songs.Length > 0 ? found.Songs : null;
    }

    /// <summary>Adds the songs to a playlist, and says so.</summary>
    internal static async Task AddToAsync(SavedPlaylist playlist, LibraryHubEntry entry, IContentHubHost host)
    {
        if (await OfAsync(entry, host, all: true) is { } songs && await host.AddToPlaylistAsync(playlist, songs))
            host.ShowStatusNotice(Strings.Format("Playlists_Added", playlist.Name), Icons.Playlist);
    }

    internal static PlaylistSong From(string path, RemoteTrackInfo details) =>
        new(path, details.Title, details.Artist, details.Album, details.ArtworkUrl, (long)details.Duration.TotalMilliseconds);

    private static SongsEntry Said(LibraryHubEntry entry) =>
        new(entry.Paths, entry.Title, entry.Artist, entry.Album, entry.ArtworkUrl, entry.Duration, entry.IsVideo);

    private static string Describe(NoSongs problem) => problem is { Problem: { } why, Link: { } link }
        ? StreamingService.Describe(why, link)
        : Strings.Get(StreamingService.Instance.IsYouTubeResolverAvailable ? "Playlists_VideoNotFound" : "Vm_MusicVideo_NeedsYtDlp.Text");
}
