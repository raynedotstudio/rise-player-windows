using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal enum ArtistArtKind
{
    Photo,
    Logo
}

// Hero media for an artist page: a streamed header video and/or Apple's background colour.
internal sealed record ArtistHeroMedia(Uri? Video, Color? BackgroundColor);

// Summary of an artist's album from Apple's catalog, used for "More albums by this artist".

// Fetches artist photos from the Apple Music artist page (mzstatic CDN) when the Internet artist art setting is on.
// Results are cached to disk and returned as a URI, following the AlbumCardArtwork pattern.
internal static class ArtistCardArtwork
{
    // Apple serves the embedded artist data only to browser-like requests.
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "artwork",
        "artists");

    private static readonly Dictionary<string, Task<Uri?>> Cache = new();
    // Caps simultaneous network calls so a long list doesn't flood the connection.
    private static readonly SemaphoreSlim Concurrency = new(6, 6);

    private static readonly HttpClient Http = CreateClient();

    internal static void ClearMemory()
    {
        lock (Cache) Cache.Clear();
    }

    public static async Task<Uri?> LoadAsync(string artistName, ArtistArtKind kind, IPlayerSettings settings)
    {
        if (!settings.InternetArtistArt || string.IsNullOrWhiteSpace(artistName))
        {
            return null;
        }

        var name = artistName.Trim();
        var key = kind + ":" + name.ToLowerInvariant();
        Task<Uri?> task;
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var cached))
            {
                cached = FetchAsync(name, kind, settings.CacheArtistArt);
                Cache[key] = cached;
            }
            task = cached;
        }

        var uri = await task.ConfigureAwait(true);
        if (uri is null)
        {
            // Failures are not kept, so a later view can retry once the network is back.
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var current) && current == task) Cache.Remove(key);
            }
        }
        return uri;
    }

    private static async Task<Uri?> FetchAsync(string artistName, ArtistArtKind kind, bool cacheToDisk)
    {
        try
        {
            var folder = ArtworkCache.FolderFor(CacheFolder, cacheToDisk);
            var cachedPath = Path.Combine(folder, CreateCacheKey(artistName, kind) + ".img");
            if (File.Exists(cachedPath)) return new Uri(cachedPath);

            var imageUrl = await FindImageUrlAsync(artistName, kind).ConfigureAwait(false);
            if (imageUrl is null) return null;

            var bytes = await SendAsync(imageUrl).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0) return null;

            return await ArtworkCache.StoreImageAsync(folder, CreateCacheKey(artistName, kind), bytes).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    // Looks up the artist on iTunes and returns the embedded data of the first matching Apple Music artist page.
    // Yields null when there is no match, the network is unavailable, or the page carries no data block.
    private static async Task<JsonDocument?> FetchArtistPageDataAsync(string artistName, CancellationToken ct)
    {
        var name = artistName.Trim();
        var term = Uri.EscapeDataString(name);
        var search = await GetJsonAsync($"https://itunes.apple.com/search?term={term}&entity=musicArtist&limit=5", ct).ConfigureAwait(false);
        if (search is null || !search.Value.TryGetProperty("results", out var results)) return null;

        foreach (var artist in results.EnumerateArray())
        {
            if (!artist.TryGetProperty("artistName", out var matchName) ||
                !string.Equals(matchName.GetString(), name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!artist.TryGetProperty("artistLinkUrl", out var link)) continue;
            if (link.GetString() is not { Length: > 0 } pageUrl) continue;

            var document = await FetchPageDataAsync(pageUrl, ct).ConfigureAwait(false);
            if (document is not null) return document;
        }

        return null;
    }

    // Apple Music page for an artist, or null when offline or when iTunes has no exact name match.
    internal static Task<string?> FindAppleMusicArtistUrlAsync(string artistName, CancellationToken ct = default)
    {
        var name = artistName.Trim();
        return FindAppleMusicLinkAsync(name, "musicArtist", "artistName", "artistLinkUrl", name, ct);
    }

    // Apple Music page for an album, or null when offline or when iTunes has no exact title match.
    internal static Task<string?> FindAppleMusicAlbumUrlAsync(string albumTitle, string artistName, CancellationToken ct = default)
    {
        var title = albumTitle.Trim();
        return FindAppleMusicLinkAsync(Uri.EscapeDataString($"{artistName} {title}".Trim()), "album", "collectionName", "collectionViewUrl", title, ct);
    }

    private static async Task<string?> FindAppleMusicLinkAsync(string escapedTerm, string entity, string nameProperty, string linkProperty, string expectedName, CancellationToken ct)
    {
        var search = await GetJsonAsync($"https://itunes.apple.com/search?term={escapedTerm}&entity={entity}&limit=5", ct).ConfigureAwait(false);
        if (search is null || !search.Value.TryGetProperty("results", out var results)) return null;

        foreach (var result in results.EnumerateArray())
        {
            if (!result.TryGetProperty(nameProperty, out var matchName) ||
                !string.Equals(matchName.GetString(), expectedName, StringComparison.OrdinalIgnoreCase)) continue;
            if (result.TryGetProperty(linkProperty, out var link) && link.GetString() is { Length: > 0 } url) return url;
        }

        return null;
    }

    // Fetches the artist's Apple Music biography text, or null when the artist page has none.
    internal static async Task<string?> LoadBioAsync(string artistName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(artistName)) return null;

        using var document = await FetchArtistPageDataAsync(artistName, ct).ConfigureAwait(false);
        return document is null ? null : FindString(document.RootElement, "bio");
    }

    // Apple's album description, or null when the album page has none.
    internal static Task<string?> LoadAlbumNotesAsync(string albumTitle, string artistName, CancellationToken ct = default) =>
        LoadAlbumNotesAsync(albumTitle, artistName, appleMusicUrl: null, ct);

    internal static async Task<string?> LoadAlbumNotesAsync(string albumTitle, string artistName, string? appleMusicUrl, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(appleMusicUrl))
        {
            using var doc = await FetchPageDataAsync(appleMusicUrl, ct).ConfigureAwait(false);
            if (doc is not null && FindString(doc.RootElement, "paragraphText") is { Length: > 0 } directNotes)
                return directNotes;
        }
        if (string.IsNullOrWhiteSpace(albumTitle)) return null;
        return await FindAlbumPageAsync(albumTitle, artistName, root => Task.FromResult(FindString(root, "paragraphText")), ct).ConfigureAwait(false);
    }

    // Apple's "Similar Artists" shelf on the artist page. Returns the names in Apple's order.
    internal static async Task<IReadOnlyList<string>> LoadSimilarArtistsAsync(string artistName, CancellationToken ct = default)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(artistName)) return names;

        using var document = await FetchArtistPageDataAsync(artistName, ct).ConfigureAwait(false);
        if (document is not null) CollectSimilarArtistNames(document.RootElement, names);
        return names;
    }

    // Looks up albums by the given artist on Apple's catalog for the "More albums by this artist" shelf.
    // The artist's albums from the public iTunes search, for when Apple Music is not signed in. Editions are left for
    // the caller to merge.
    internal static async Task<IReadOnlyList<CatalogAlbum>> LoadArtistAlbumsAsync(string artistName, CancellationToken ct = default)
    {
        var albums = new List<CatalogAlbum>();
        if (string.IsNullOrWhiteSpace(artistName)) return albums;

        var term = Uri.EscapeDataString(artistName.Trim());
        var search = await GetJsonAsync($"https://itunes.apple.com/search?term={term}&entity=album&limit=50", ct).ConfigureAwait(false);
        if (search is null || !search.Value.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return albums;

        foreach (var item in results.EnumerateArray())
        {
            var collectionType = ReadStringProperty(item, "collectionType");
            if (!string.IsNullOrEmpty(collectionType) && !string.Equals(collectionType, "Album", StringComparison.OrdinalIgnoreCase))
                continue;

            var artist = ReadStringProperty(item, "artistName");
            var title = ReadStringProperty(item, "collectionName");
            var url = ReadStringProperty(item, "collectionViewUrl");
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                continue;
            if (!string.Equals(artist.Trim(), artistName.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            var trimmedTitle = title.Trim();
            if (IsSingleOrEp(trimmedTitle, item))
                continue;

            var art = ReadStringProperty(item, "artworkUrl100");
            if (!string.IsNullOrWhiteSpace(art))
                art = art.Replace("100x100bb", "600x600bb", StringComparison.OrdinalIgnoreCase);

            uint year = 0;
            var releaseDate = ReadStringProperty(item, "releaseDate");
            if (releaseDate is { Length: >= 4 } && uint.TryParse(releaseDate.AsSpan(0, 4), out var parsedYear))
                year = parsedYear;

            var trackCount = item.TryGetProperty("trackCount", out var count) && count.TryGetInt32(out var tracks) ? tracks : 0;
            var id = item.TryGetProperty("collectionId", out var collectionId) ? collectionId.ToString() : url;
            albums.Add(new CatalogAlbum(id, trimmedTitle, artist.Trim(), url, art, year, trackCount)
            {
                IsClean = ReadStringProperty(item, "collectionExplicitness") == "cleaned",
            });
        }

        return albums;
    }

    private static bool IsSingleOrEp(string title, JsonElement item)
    {
        if (title.EndsWith(" - Single", StringComparison.OrdinalIgnoreCase) ||
            title.EndsWith(" - EP", StringComparison.OrdinalIgnoreCase) ||
            title.EndsWith(" (Single)", StringComparison.OrdinalIgnoreCase) ||
            title.EndsWith(" (EP)", StringComparison.OrdinalIgnoreCase))
            return true;

        if (item.TryGetProperty("trackCount", out var trackCountProp) &&
            trackCountProp.ValueKind == JsonValueKind.Number &&
            trackCountProp.TryGetInt32(out var trackCount) &&
            trackCount > 0 &&
            trackCount < 5)
            return true;

        return false;
    }

    // Finds the bubble shelf whose header is "Similar Artists" and reads each artist's title.
    private static void CollectSimilarArtistNames(JsonElement element, List<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (IsSimilarArtistsShelf(element) &&
                element.TryGetProperty("items", out var items) &&
                items.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in items.EnumerateArray())
                {
                    if (ReadShelfItemTitle(entry) is { Length: > 0 } text && !names.Contains(text))
                        names.Add(text);
                }
                return;
            }

            foreach (var property in element.EnumerateObject())
            {
                CollectSimilarArtistNames(property.Value, names);
                if (names.Count > 0) return;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                CollectSimilarArtistNames(child, names);
                if (names.Count > 0) return;
            }
        }
    }

    // Apple nests the shelf title either directly on the header or under header.item.titleLink.
    private static bool IsSimilarArtistsShelf(JsonElement shelf)
    {
        if (!shelf.TryGetProperty("header", out var header) || header.ValueKind != JsonValueKind.Object) return false;
        var title = ReadStringProperty(header, "title")
            ?? (header.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object
                ? ReadStringProperty(item, "title") ?? (item.TryGetProperty("titleLink", out var link) ? ReadStringProperty(link, "title") : null)
                : null);
        return string.Equals(title, "Similar Artists", StringComparison.OrdinalIgnoreCase);
    }

    // A shelf entry carries its artist name as a plain title or under titleLink.
    private static string? ReadShelfItemTitle(JsonElement entry) =>
        ReadStringProperty(entry, "title")
        ?? (entry.TryGetProperty("titleLink", out var link) && link.ValueKind == JsonValueKind.Object ? ReadStringProperty(link, "title") : null);

    private static string? ReadStringProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Depth-first search for the first non-empty string stored under key.
    private static string? FindString(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
                return text;

            foreach (var property in element.EnumerateObject())
            {
                var found = FindString(property.Value, key);
                if (found is not null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindString(item, key);
                if (found is not null) return found;
            }
        }

        return null;
    }

    // The iTunes search resolves the name to an Apple Music artist page; the page's embedded data holds the artwork.
    // Streamed, not cached: the hero plays the artist's Apple Music header video when one exists.
    // Also returns Apple's artist background colour when the page sets one.
    internal static async Task<ArtistHeroMedia?> LoadHeroMediaAsync(string artistName, IPlayerSettings settings, CancellationToken ct = default)
    {
        if (!settings.InternetArtistArt || string.IsNullOrWhiteSpace(artistName)) return null;

        using var document = await FetchArtistPageDataAsync(artistName, ct).ConfigureAwait(false);
        if (document is null) return null;

        return await BuildHeroMediaAsync(document.RootElement, settings.AnimatedArt, ct).ConfigureAwait(false);
    }

    // Reads Apple's album page for the animated album art and the album's background colour. Returns null when neither exists.
    internal static Task<ArtistHeroMedia?> LoadAlbumHeroMediaAsync(string albumTitle, string artistName, IPlayerSettings settings, CancellationToken ct = default) =>
        LoadAlbumHeroMediaAsync(albumTitle, artistName, settings, appleMusicUrl: null, ct);

    internal static async Task<ArtistHeroMedia?> LoadAlbumHeroMediaAsync(string albumTitle, string artistName, IPlayerSettings settings, string? appleMusicUrl, CancellationToken ct = default)
    {
        if (!settings.InternetArtistArt) return null;
        if (!string.IsNullOrWhiteSpace(appleMusicUrl))
        {
            using var doc = await FetchPageDataAsync(appleMusicUrl, ct).ConfigureAwait(false);
            if (doc is not null)
            {
                var direct = await BuildHeroMediaAsync(doc.RootElement, settings.AnimatedArt, ct).ConfigureAwait(false);
                if (direct is not null) return direct;
            }
        }
        if (string.IsNullOrWhiteSpace(albumTitle)) return null;
        return await FindAlbumPageAsync(albumTitle, artistName, root => BuildHeroMediaAsync(root, settings.AnimatedArt, ct), ct).ConfigureAwait(false);
    }

    // Searches iTunes for the album and runs read on each matching Apple Music album page until one yields a result.
    private static async Task<T?> FindAlbumPageAsync<T>(string albumTitle, string artistName, Func<JsonElement, Task<T?>> read, CancellationToken ct) where T : class
    {
        var term = Uri.EscapeDataString($"{artistName} {albumTitle}".Trim());
        var search = await GetJsonAsync($"https://itunes.apple.com/search?term={term}&entity=album&limit=5", ct).ConfigureAwait(false);
        if (search is null || !search.Value.TryGetProperty("results", out var results)) return null;

        foreach (var album in results.EnumerateArray())
        {
            if (!album.TryGetProperty("collectionName", out var name) ||
                !string.Equals(name.GetString(), albumTitle.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!album.TryGetProperty("collectionViewUrl", out var link)) continue;
            if (link.GetString() is not { Length: > 0 } pageUrl) continue;

            using var document = await FetchPageDataAsync(pageUrl, ct).ConfigureAwait(false);
            if (document is null) continue;

            var result = await read(document.RootElement).ConfigureAwait(false);
            if (result is not null) return result;
        }

        return null;
    }

    // Shared by artist and album pages: the animated header video (when enabled) and Apple's background colour.
    private static async Task<ArtistHeroMedia?> BuildHeroMediaAsync(JsonElement root, bool includeVideo, CancellationToken ct)
    {
        var master = includeVideo ? FindVideoUrl(root) : null;
        var video = master is null ? null : await ResolveBestVariantAsync(master, ct).ConfigureAwait(false) ?? master;
        var background = FindBackground(root);
        return video is null && background is null ? null : new ArtistHeroMedia(video, background);
    }

    // Loads an Apple Music page and parses its embedded data block. Null when the page or block is unavailable.
    private static async Task<JsonDocument?> FetchPageDataAsync(string pageUrl, CancellationToken ct)
    {
        var html = await SendStringAsync(new Uri(pageUrl), ct).ConfigureAwait(false);
        if (html is null) return null;
        var match = Regex.Match(html, @"<script type=""application/json"" id=""serialized-server-data"">(.*?)</script>", RegexOptions.Singleline);
        return match.Success ? JsonDocument.Parse(match.Groups[1].Value) : null;
    }

    // Prefers the wide video preview frame's background (matches the header video), then colorBackdropArtwork.
    private static Color? FindBackground(JsonElement element) =>
        FindPaletteUnder(element, "wideVideoArtwork") ?? FindPaletteUnder(element, "colorBackdropArtwork");

    // Reads the first bgColor beneath the named artwork key.
    private static Color? FindPaletteUnder(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(key, out var artwork) && artwork.ValueKind == JsonValueKind.Object)
            {
                var background = FindPaletteIn(artwork);
                if (background is not null) return background;
            }

            foreach (var property in element.EnumerateObject())
            {
                var found = FindPaletteUnder(property.Value, key);
                if (found is not null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindPaletteUnder(item, key);
                if (found is not null) return found;
            }
        }

        return null;
    }

    // Finds the first bgColor beneath the element.
    private static Color? FindPaletteIn(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("bgColor", out var bg) &&
                ParseHex(bg.GetString()) is { } background)
            {
                return background;
            }

            foreach (var property in element.EnumerateObject())
            {
                var found = FindPaletteIn(property.Value);
                if (found is not null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindPaletteIn(item);
                if (found is not null) return found;
            }
        }

        return null;
    }

    // Parses Apple's 6-digit hex colour (no #).
    private static Color? ParseHex(string? hex)
    {
        if (hex is not { Length: 6 } || !int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb)) return null;
        return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }


    // Picks the header video: the wide 16:9 artwork first (the hero is landscape), then any videoArtwork.
    private static Uri? FindVideoUrl(JsonElement element)
    {
        return FindVideoUnder(element, "wideVideoArtwork") ?? FindVideoUnder(element, "videoArtwork");
    }

    private static Uri? FindVideoUnder(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(key, out var video) && video.ValueKind == JsonValueKind.Object)
            {
                var found = FindPlayableString(video);
                if (found is not null) return found;
            }

            foreach (var property in element.EnumerateObject())
            {
                var nested = FindVideoUnder(property.Value, key);
                if (nested is not null) return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindVideoUnder(item, key);
                if (nested is not null) return nested;
            }
        }

        return null;
    }

    // Reads an HLS master playlist and returns the highest-bitrate variant. H.264 is preferred over HEVC
    // because it decodes on every Windows machine. Returns null if the playlist can't be read or parsed.
    private static async Task<Uri?> ResolveBestVariantAsync(Uri master, CancellationToken ct)
    {
        var text = await SendStringAsync(master, ct).ConfigureAwait(false);
        if (text is null) return null;

        Uri? best = null;
        long bestScore = -1;
        string? pendingInfo = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
            {
                pendingInfo = line;
                continue;
            }
            if (pendingInfo is null || line.Length == 0 || line.StartsWith('#')) continue;

            var bandwidth = Regex.Match(pendingInfo, @"(?<![A-Z-])BANDWIDTH=(\d+)");
            var pendingResolution = Regex.Match(pendingInfo, @"RESOLUTION=(\d+)x(\d+)");
            var codecs = Regex.Match(pendingInfo, @"CODECS=""([^""]+)""");
            pendingInfo = null;
            if (!bandwidth.Success || !Uri.TryCreate(master, line, out var uri)) continue;

            // H.264 plays everywhere (HEVC needs an optional codec). Above 1080p only costs start-up time and decoding for
            // art shown at a few hundred pixels, so larger variants rank below every 1080p-or-smaller one.
            var score = long.Parse(bandwidth.Groups[1].Value);
            if (codecs.Success && codecs.Groups[1].Value.StartsWith("avc1", StringComparison.OrdinalIgnoreCase)) score += 1L << 42;
            if (!IsLargerThan1080p(pendingResolution)) score += 1L << 41;
            if (score > bestScore)
            {
                bestScore = score;
                best = uri;
            }
        }

        return best;
    }

    private static bool IsLargerThan1080p(Match resolution) =>
        resolution.Success &&
        long.Parse(resolution.Groups[1].Value) * long.Parse(resolution.Groups[2].Value) > 1920L * 1080;

    private static Uri? FindPlayableString(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (text is { Length: > 0 } && (text.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || text.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) &&
                Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                return uri;
            }
            return null;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var found = FindPlayableString(property.Value);
                if (found is not null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindPlayableString(item);
                if (found is not null) return found;
            }
        }

        return null;
    }

    private static async Task<Uri?> FindImageUrlAsync(string artistName, ArtistArtKind kind)
    {
        var term = Uri.EscapeDataString(artistName);
        var search = await GetJsonAsync($"https://itunes.apple.com/search?term={term}&entity=musicArtist&limit=5").ConfigureAwait(false);
        if (search is null || !search.Value.TryGetProperty("results", out var results)) return null;

        foreach (var artist in results.EnumerateArray())
        {
            if (!artist.TryGetProperty("artistName", out var name) ||
                !string.Equals(name.GetString(), artistName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!artist.TryGetProperty("artistLinkUrl", out var link) && !artist.TryGetProperty("artistViewUrl", out link)) continue;
            if (link.GetString() is not { Length: > 0 } pageUrl) continue;

            var image = await FindArtistImageAsync(pageUrl, kind).ConfigureAwait(false);
            if (image is not null) return image;
        }

        return null;
    }

    private static async Task<Uri?> FindArtistImageAsync(string pageUrl, ArtistArtKind kind)
    {
        var html = await SendStringAsync(new Uri(pageUrl)).ConfigureAwait(false);
        if (html is null) return null;

        var match = Regex.Match(html, @"<script type=""application/json"" id=""serialized-server-data"">(.*?)</script>", RegexOptions.Singleline);
        if (!match.Success) return null;

        using var document = JsonDocument.Parse(match.Groups[1].Value);
        return kind == ArtistArtKind.Logo
            ? BuildUri(FindArtworkTemplate(document.RootElement, "artistLogo"), 1600, 600, "bb", "png")
            : BuildUri(FindArtworkTemplate(document.RootElement, "circleArtwork"), 1050, 1050, "cc", "jpg");
    }

    private static Uri? BuildUri(string? template, int width, int height, string crop, string format)
    {
        if (template is null) return null;

        return new Uri(template.Replace("{w}", width.ToString(), StringComparison.Ordinal)
                               .Replace("{h}", height.ToString(), StringComparison.Ordinal)
                               .Replace("{c}", crop, StringComparison.Ordinal)
                               .Replace("{f}", format, StringComparison.Ordinal));
    }

    private static string? FindArtworkTemplate(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(key, out var artwork) &&
                artwork.ValueKind == JsonValueKind.Object &&
                artwork.TryGetProperty("dictionary", out var dictionary) &&
                dictionary.TryGetProperty("url", out var url) &&
                url.GetString() is { Length: > 0 } template)
            {
                return template;
            }

            foreach (var property in element.EnumerateObject())
            {
                var found = FindArtworkTemplate(property.Value, key);
                if (found is not null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindArtworkTemplate(item, key);
                if (found is not null) return found;
            }
        }

        return null;
    }

    private static async Task<JsonElement?> GetJsonAsync(string url, CancellationToken ct = default)
    {
        var bytes = await SendAsync(new Uri(url), ct).ConfigureAwait(false);
        if (bytes is null) return null;

        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    private static async Task<string?> SendStringAsync(Uri url, CancellationToken ct = default)
    {
        var bytes = await SendAsync(url, ct).ConfigureAwait(false);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    private static async Task<byte[]?> SendAsync(Uri url, CancellationToken ct = default)
    {
        if (!NetworkStatus.HasInternetAccess()) return null;
        try
        {
            await Concurrency.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // A dropped, torn-down, cancelled or timed-out request just means no artwork for this request.
            return null;
        }
        finally
        {
            Concurrency.Release();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate })
        {
            Timeout = TimeSpan.FromSeconds(8),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    private static string CreateCacheKey(string artistName, ArtistArtKind kind)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"apple-music-{kind}:" + artistName.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }
}
