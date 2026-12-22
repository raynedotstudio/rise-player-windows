using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal enum ArtistArtKind
{
    Photo,
    Logo
}

/// <summary>The top of an artist's or album's page: motion artwork to stream and/or Apple's background colour.</summary>
internal sealed record ArtistHeroMedia(Uri? Video, Color? BackgroundColor);

/// <summary>
/// The pictures and words artist and album pages take from Apple Music (<see cref="AppleMusicPages"/>), as far as the
/// user's settings allow. Photos and logos are kept as files; motion artwork is always streamed.
/// </summary>
internal static class ArtistCardArtwork
{
    private const int PhotoSize = 1050;
    private const int LogoWidth = 1600;
    private const int LogoHeight = 600;

    private static readonly SessionLookupCache<Uri> Images = new(capacity: 2048, StringComparer.OrdinalIgnoreCase);
    private static readonly SessionLookupCache<IReadOnlyList<CatalogAlbum>> ArtistAlbums = new(capacity: 64, StringComparer.OrdinalIgnoreCase);

    internal static void ClearMemory()
    {
        Images.Clear();
        AppleMusicPages.ClearMemory();
    }

    /// <summary>The artist's photo or logo as a file on disk; null when Apple has none or artist art is off.</summary>
    internal static Task<Uri?> LoadAsync(string artistName, ArtistArtKind kind, IPlayerSettings settings,
        RequestPriority priority = RequestPriority.List, string? appleMusicId = null)
    {
        if (!settings.InternetArtistArt || string.IsNullOrWhiteSpace(artistName)) return Task.FromResult<Uri?>(null);
        var name = artistName.Trim();
        var folder = ArtworkCache.FolderFor(ArtworkCache.ArtistFolder, settings.CacheArtistArt);
        return Images.GetOrAddAsync($"{kind}:{name}", () => Task.Run(() => FetchAsync(name, kind, folder, priority, appleMusicId)));
    }

    private static async Task<Uri?> FetchAsync(string artistName, ArtistArtKind kind, string folder, RequestPriority priority, string? appleMusicId)
    {
        try
        {
            var file = FileNameFor(artistName, kind);
            var stored = Path.Combine(folder, file + ".img");
            if (File.Exists(stored)) return new Uri(stored);

            var page = await AppleMusicPages.FindArtistAsync(artistName, priority, appleMusicId).ConfigureAwait(false);
            var url = kind == ArtistArtKind.Logo ? page?.LogoUrl(LogoWidth, LogoHeight) : page?.PhotoUrl(PhotoSize);
            if (url is null || await AppleMusicPages.DownloadAsync(url, priority).ConfigureAwait(false) is not { Length: > 0 } bytes) return null;
            return await ArtworkCache.StoreImageAsync(folder, file, bytes).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append("streaming.log", $"An artist picture could not be kept: {ex.Message}");
            return null;
        }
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
            ? await HeroOfAsync(await FindArtistAsync(artistName, appleMusicId, cancellationToken).ConfigureAwait(false), settings, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>Apple's description of an album; null when there is none.</summary>
    internal static async Task<string?> LoadAlbumNotesAsync(string albumTitle, string artistName, string? appleMusicUrl, CancellationToken cancellationToken) =>
        (await FindAlbumAsync(albumTitle, artistName, appleMusicUrl, cancellationToken).ConfigureAwait(false))?.AlbumNotes;

    /// <summary>
    /// The motion artwork and colour of an album's page, or of the playlist at <paramref name="appleMusicUrl"/> when
    /// no title is given; null when there is neither or artist art is off.
    /// </summary>
    internal static async Task<ArtistHeroMedia?> LoadAlbumHeroMediaAsync(string albumTitle, string artistName, IPlayerSettings settings,
        string? appleMusicUrl = null, CancellationToken cancellationToken = default) =>
        settings.InternetArtistArt
            ? await HeroOfAsync(await FindAlbumAsync(albumTitle, artistName, appleMusicUrl, cancellationToken).ConfigureAwait(false), settings, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// The artist's albums from the public iTunes search, for when Apple Music is not signed in. Editions are left for
    /// the caller to merge.
    /// </summary>
    internal static async Task<IReadOnlyList<CatalogAlbum>> LoadArtistAlbumsAsync(string artistName, CancellationToken cancellationToken)
    {
        var name = artistName.Trim();
        if (name.Length == 0) return [];
        return await ArtistAlbums.GetOrAddAsync(name, async () =>
        {
            using var search = await AppleMusicPages.SearchITunesAsync(name, "album", limit: 50, RequestPriority.Page).ConfigureAwait(false);
            return search is null ? null : AppleMusicLinkParser.ParseAlbumSearch(search.RootElement, name);
        }, cancellationToken).ConfigureAwait(false) ?? [];
    }

    private static Task<AppleMusicPage?> FindArtistAsync(string artistName, string? appleMusicId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(artistName)
            ? Task.FromResult<AppleMusicPage?>(null)
            : AppleMusicPages.FindArtistAsync(artistName, RequestPriority.Page, appleMusicId, cancellationToken);

    private static Task<AppleMusicPage?> FindAlbumAsync(string albumTitle, string artistName, string? appleMusicUrl, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(albumTitle) && string.IsNullOrWhiteSpace(appleMusicUrl)
            ? Task.FromResult<AppleMusicPage?>(null)
            : AppleMusicPages.FindAlbumAsync(albumTitle, artistName, appleMusicUrl, cancellationToken);

    private static async Task<ArtistHeroMedia?> HeroOfAsync(AppleMusicPage? page, IPlayerSettings settings, CancellationToken cancellationToken)
    {
        if (page is null) return null;
        var video = settings.AnimatedArt && page.Video is { } master
            ? await AppleMusicPages.VideoStreamAsync(master, cancellationToken).ConfigureAwait(false)
            : null;
        Color? background = page.Background is { } rgb ? Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
        return video is null && background is null ? null : new ArtistHeroMedia(video, background);
    }

    private static string FileNameFor(string artistName, ArtistArtKind kind) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"apple-music-{kind}:" + artistName.ToLowerInvariant())))[..32];
}
