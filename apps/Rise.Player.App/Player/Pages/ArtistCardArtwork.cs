using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The top of an artist's or album's page: motion artwork to stream and/or Apple's background colour.</summary>
internal sealed record ArtistHeroMedia(Uri? Video, Color? BackgroundColor);

/// <summary>
/// The pictures and words artist and album pages take from Apple Music's public pages, as far as the user's settings
/// allow. Photos and logos are kept as files; motion artwork is always streamed.
/// </summary>
internal static class ArtistCardArtwork
{
    // Motion artwork is faded behind a page's title, where more detail than this cannot be seen.
    private const int HeroVideoSize = 640;

    private static StreamingClient Client => StreamingShell.Client;

    // With the artist pictures, so clearing those clears the pages too. Null keeps nothing on disk.
    private static string? PagesFolder =>
        PlayerSettingsStore.Instance.CacheArtistArt ? Path.Combine(ArtworkCache.ArtistFolder, "pages") : null;

    internal static void ClearMemory() => Client.ForgetPages();

    /// <summary>The artist's photo or logo as a file on disk; null when Apple has none or artist art is off.</summary>
    internal static async Task<Uri?> LoadAsync(string artistName, ApplePicture picture, IPlayerSettings settings,
        RequestPriority priority = RequestPriority.List, string? appleMusicId = null)
    {
        if (!settings.InternetArtistArt || string.IsNullOrWhiteSpace(artistName)) return null;
        var folder = ArtworkCache.FolderFor(ArtworkCache.ArtistFolder, settings.CacheArtistArt);
        var file = await Client.ArtistPictureAsync(artistName, picture, appleMusicId, priority, folder, PagesFolder).ConfigureAwait(false);
        return file is null ? null : new Uri(file);
    }

    /// <summary>The artist's Apple Music biography; null when there is none.</summary>
    internal static async Task<string?> LoadBioAsync(string artistName, string? appleMusicId, CancellationToken cancellationToken) =>
        (await FindArtistAsync(artistName, appleMusicId, cancellationToken).ConfigureAwait(false))?.Bio;

    /// <summary>The names of the artists Apple lists as similar, in Apple's order.</summary>
    internal static async Task<IReadOnlyList<string>> LoadSimilarArtistsAsync(string artistName, string? appleMusicId, CancellationToken cancellationToken) =>
        (await FindArtistAsync(artistName, appleMusicId, cancellationToken).ConfigureAwait(false))?.SimilarArtists ?? [];

    /// <summary>The motion artwork and colour of the artist's page; null when there is neither or artist art is off.</summary>
    internal static async Task<ArtistHeroMedia?> LoadHeroMediaAsync(string artistName, string? appleMusicId, IPlayerSettings settings, CancellationToken cancellationToken) =>
        settings.InternetArtistArt
            ? await HeroOfAsync(await FindArtistAsync(artistName, appleMusicId, cancellationToken).ConfigureAwait(false), settings, HeroVideoSize, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>Apple's description of an album; null when there is none.</summary>
    internal static async Task<string?> LoadAlbumNotesAsync(string albumTitle, string artistName, string? appleMusicUrl, CancellationToken cancellationToken) =>
        (await FindAlbumAsync(albumTitle, artistName, appleMusicUrl, cancellationToken).ConfigureAwait(false))?.AlbumNotes;

    /// <summary>
    /// The motion artwork and colour of an album's page, or of the playlist at <paramref name="appleMusicUrl"/> when
    /// no title is given; null when there is neither or artist art is off.
    /// </summary>
    internal static async Task<ArtistHeroMedia?> LoadAlbumHeroMediaAsync(string albumTitle, string artistName, IPlayerSettings settings,
        string? appleMusicUrl = null, int shownSize = HeroVideoSize, CancellationToken cancellationToken = default) =>
        settings.InternetArtistArt
            ? await HeroOfAsync(await FindAlbumAsync(albumTitle, artistName, appleMusicUrl, cancellationToken).ConfigureAwait(false), settings, shownSize, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// The artist's albums from the public iTunes search, for when Apple Music is not signed in. Editions are left for
    /// the caller to merge.
    /// </summary>
    internal static async Task<IReadOnlyList<CatalogAlbum>> LoadArtistAlbumsAsync(string artistName, CancellationToken cancellationToken) =>
        await Client.PublicArtistAlbumsAsync(artistName, cancellationToken).ConfigureAwait(false) ?? [];

    private static Task<AppleMusicPage?> FindArtistAsync(string artistName, string? appleMusicId, CancellationToken cancellationToken) =>
        Client.ArtistPageAsync(artistName, appleMusicId, RequestPriority.Page, PagesFolder, cancellationToken);

    private static Task<AppleMusicPage?> FindAlbumAsync(string albumTitle, string artistName, string? appleMusicUrl, CancellationToken cancellationToken) =>
        Client.AlbumPageAsync(albumTitle, artistName, string.IsNullOrWhiteSpace(appleMusicUrl) ? null : appleMusicUrl, PagesFolder, cancellationToken);

    private static async Task<ArtistHeroMedia?> HeroOfAsync(AppleMusicPage? page, IPlayerSettings settings, int shownSize, CancellationToken cancellationToken)
    {
        if (page is null) return null;
        var video = settings.AnimatedArt && page.Video is { } master
            ? await Client.ArtworkStreamAsync(master, shownSize, cancellationToken).ConfigureAwait(false)
            : null;
        Color? background = page.Background is { } rgb ? Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
        return video is null && background is null ? null : new ArtistHeroMedia(video, background);
    }
}
