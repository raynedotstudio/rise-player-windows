using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>What is waiting for a request: a page the user has open comes before a long list filling in its pictures.</summary>
internal enum RequestPriority
{
    Page,
    List
}

/// <summary>
/// Apple Music's public artist and album pages, found by name through the iTunes search and needing no sign-in. Each
/// page is read once however many parts of the app ask about it, and kept on disk for a week, so opening an artist or
/// album again needs no request. A null answer is a request that failed; a page Apple does not have is
/// <see cref="AppleMusicPage.Empty"/>. Nothing here throws for a network failure.
/// </summary>
internal static class AppleMusicPages
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(7);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    // With the artist pictures, so clearing those clears these too.
    private static readonly string CacheFolder = Path.Combine(ArtworkCache.ArtistFolder, "pages");

    private static readonly SessionLookupCache<AppleMusicPage> Pages = new(capacity: 512, StringComparer.OrdinalIgnoreCase);
    private static readonly SessionLookupCache<Uri> VideoStreams = new(capacity: 128);

    // Lists have their own allowance, so a library full of artists waiting for pictures never holds up an open page.
    private static readonly SemaphoreSlim PageRequests = new(8, 8);
    private static readonly SemaphoreSlim ListRequests = new(4, 4);

    private static readonly HttpClient Http = CreateClient();

    internal static void ClearMemory() => Pages.Clear();

    /// <summary>
    /// The page of the artist with exactly this name. <paramref name="appleMusicId"/> is the artist's id when it is
    /// known, which saves the search.
    /// </summary>
    internal static Task<AppleMusicPage?> FindArtistAsync(string name, RequestPriority priority, string? appleMusicId = null, CancellationToken cancellationToken = default)
    {
        var artist = name.Trim();
        return GetAsync($"artist\n{artist}", async () =>
        {
            if (appleMusicId is { } id && AppleMusicLink.IsNumeric(id) &&
                await ReadAsync($"https://music.apple.com/us/artist/{id}", priority).ConfigureAwait(false) is { } known) return known;
            // Artists can share a name; the one with a photo is the one people know.
            return await FirstMatchAsync(artist, "musicArtist", "artistName", "artistLinkUrl", artist,
                page => page.PhotoTemplate is not null, priority).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// The album's page: the one at <paramref name="url"/> when that is known, or else the one with exactly this
    /// title that the artist's name brings up.
    /// </summary>
    internal static Task<AppleMusicPage?> FindAlbumAsync(string title, string artist, string? url = null, CancellationToken cancellationToken = default)
    {
        var album = title.Trim();
        return GetAsync(url is null ? $"album\n{artist.Trim()}\n{album}" : $"page\n{url}", async () =>
        {
            var known = url is null ? null : await ReadAsync(url, RequestPriority.Page).ConfigureAwait(false);
            if (known is { HasHero: true } || album.Length == 0) return known;
            return await FirstMatchAsync($"{artist} {album}".Trim(), "album", "collectionName", "collectionViewUrl", album,
                page => page.HasHero, RequestPriority.Page).ConfigureAwait(false) ?? known;
        }, cancellationToken);
    }

    /// <summary>The address of the artist's page; null when offline or when no artist has exactly this name.</summary>
    internal static async Task<string?> FindArtistUrlAsync(string name)
    {
        var artist = name.Trim();
        var urls = await SearchAsync(artist, "musicArtist", "artistName", "artistLinkUrl", artist, RequestPriority.Page).ConfigureAwait(false);
        return urls is { Count: > 0 } ? urls[0] : null;
    }

    /// <summary>The address of the album's page; null when offline or when no album has exactly this title.</summary>
    internal static async Task<string?> FindAlbumUrlAsync(string title, string artist)
    {
        var album = title.Trim();
        var urls = await SearchAsync($"{artist} {album}".Trim(), "album", "collectionName", "collectionViewUrl", album, RequestPriority.Page).ConfigureAwait(false);
        return urls is { Count: > 0 } ? urls[0] : null;
    }

    /// <summary>The stream of a page's motion artwork that suits the size it is shown at.</summary>
    internal static async Task<Uri> VideoStreamAsync(Uri master, CancellationToken cancellationToken) =>
        await VideoStreams.GetOrAddAsync(master.AbsoluteUri, async () =>
            await DownloadAsync(master, RequestPriority.Page).ConfigureAwait(false) is { } playlist
                ? HlsVariantPicker.PickForArtwork(Encoding.UTF8.GetString(playlist), master)
                : null, cancellationToken).ConfigureAwait(false) ?? master;

    /// <summary>The iTunes search's answer for <paramref name="entity"/>; null when it could not be asked.</summary>
    internal static async Task<JsonDocument?> SearchITunesAsync(string term, string entity, int limit, RequestPriority priority)
    {
        var url = new Uri($"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity={entity}&limit={limit}");
        if (await DownloadAsync(url, priority).ConfigureAwait(false) is not { } json) return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The bytes at a public address; null when they could not be read.</summary>
    internal static async Task<byte[]?> DownloadAsync(Uri url, RequestPriority priority)
    {
        if (!NetworkStatus.HasInternetAccess()) return null;
        var requests = priority == RequestPriority.Page ? PageRequests : ListRequests;
        await requests.WaitAsync().ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(RequestTimeout);
            return await Http.GetByteArrayAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            requests.Release();
        }
    }

    // The page on disk while it is fresh, then the page online, then whatever is on disk. Off the calling thread, as
    // callers are pages opening on the UI thread.
    private static Task<AppleMusicPage?> GetAsync(string key, Func<Task<AppleMusicPage?>> find, CancellationToken cancellationToken) =>
        Pages.GetOrAddAsync(key, () => Task.Run(async () =>
        {
            var file = PlayerSettingsStore.Instance.CacheArtistArt ? Path.Combine(CacheFolder, FileNameFor(key)) : null;
            var stored = file is null ? null : Load(file);
            if (stored is { IsFresh: true }) return stored.Page;

            var found = await find().ConfigureAwait(false);
            if (found is not null && file is not null && !ReferenceEquals(found, AppleMusicPage.Empty)) Save(file, found);
            return found ?? stored?.Page;
        }), cancellationToken);

    private static async Task<AppleMusicPage?> FirstMatchAsync(string term, string entity, string nameProperty, string linkProperty, string expectedName,
        Predicate<AppleMusicPage> isWanted, RequestPriority priority)
    {
        if (await SearchAsync(term, entity, nameProperty, linkProperty, expectedName, priority).ConfigureAwait(false) is not { } urls) return null;
        if (urls.Count == 0) return AppleMusicPage.Empty;
        AppleMusicPage? first = null;
        foreach (var url in urls)
        {
            var page = await ReadAsync(url, priority).ConfigureAwait(false);
            if (page is not null && isWanted(page)) return page;
            first ??= page;
        }
        return first;
    }

    // The pages of the results named exactly as asked; null when the search failed.
    private static async Task<IReadOnlyList<string>?> SearchAsync(string term, string entity, string nameProperty, string linkProperty, string expectedName, RequestPriority priority)
    {
        using var search = await SearchITunesAsync(term, entity, limit: 5, priority).ConfigureAwait(false);
        if (search is null || !search.RootElement.TryGetProperty("results", out var results)) return null;
        var urls = new List<string>();
        foreach (var result in results.EnumerateArray())
        {
            if (result.TryGetProperty(nameProperty, out var name) &&
                string.Equals(name.GetString(), expectedName, StringComparison.OrdinalIgnoreCase) &&
                result.TryGetProperty(linkProperty, out var link) && link.GetString() is { Length: > 0 } url) urls.Add(url);
        }
        return urls;
    }

    private static async Task<AppleMusicPage?> ReadAsync(string url, RequestPriority priority) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && await DownloadAsync(uri, priority).ConfigureAwait(false) is { } html
            ? AppleMusicPageParser.Parse(html)
            : null;

    private sealed record StoredPage(AppleMusicPage Page, bool IsFresh);

    private static StoredPage? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            var page = JsonSerializer.Deserialize(stream, AppJsonContext.Default.AppleMusicPage);
            return page is null ? null : new StoredPage(page, DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < KeptFor);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Written aside and moved into place, so a page is never read half written.
    private static void Save(string file, AppleMusicPage page)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            var partial = file + ".tmp";
            using (var stream = File.Create(partial)) JsonSerializer.Serialize(stream, page, AppJsonContext.Default.AppleMusicPage);
            File.Move(partial, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append("streaming.log", $"An Apple Music page could not be kept: {ex.Message}");
        }
    }

    private static string FileNameFor(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..32] + ".json";

    // Apple serves the data only to browser-like requests.
    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(StreamingHttp.BrowserUserAgent);
        return client;
    }
}
