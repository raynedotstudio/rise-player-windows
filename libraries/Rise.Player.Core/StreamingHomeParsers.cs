using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

internal static class StreamingJsonHelpers
{
    internal static string ReadString(this JsonElement element, string propertyName, string fallback = "") =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? fallback
            : fallback;

    internal static int ReadInt(this JsonElement element, string propertyName, int fallback = 0) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out var value)
            ? value
            : fallback;

    internal static JsonElement? ReadObject(this JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Object
            ? prop
            : null;

    internal static IEnumerable<JsonElement> ReadArray(this JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Array
            ? prop.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    internal static string? ReadFirstImageUrl(this JsonElement element, string arrayName = "images")
    {
        foreach (var image in element.ReadArray(arrayName))
        {
            var url = image.ReadString("url");
            if (!string.IsNullOrWhiteSpace(url)) return url;
        }
        return null;
    }

    internal static uint ParseReleaseYear(string? releaseDate)
    {
        if (string.IsNullOrWhiteSpace(releaseDate) || releaseDate.Length < 4) return 0;
        return uint.TryParse(releaseDate.AsSpan(0, 4), out var year) ? year : 0;
    }
}

public static class SpotifyHomeParser
{
    public static StreamingAccountProfile ParseProfile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var displayName = root.ReadString("display_name");
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = root.ReadString("id", "Spotify User");
        var product = root.ReadString("product");
        var subtitle = string.IsNullOrWhiteSpace(product)
            ? "Spotify"
            : $"Spotify {char.ToUpperInvariant(product[0])}{product[1..]}";
        var avatar = root.ReadFirstImageUrl();
        return new StreamingAccountProfile(StreamingProvider.Spotify, IsSignedIn: true, displayName, subtitle, avatar);
    }

    public static IReadOnlyList<StreamingHomeItem> ParseTracks(string json, bool wrappedInPlayHistory)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StreamingHomeItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in document.RootElement.ReadArray("items"))
        {
            var track = wrappedInPlayHistory ? raw.ReadObject("track") : raw;
            if (track is not { } t) continue;

            var id = t.ReadString("id");
            var title = t.ReadString("name");
            if (string.IsNullOrWhiteSpace(title)) continue;
            if (!string.IsNullOrWhiteSpace(id) && !seenIds.Add(id)) continue;

            var artists = JoinArtistNames(t);
            var album = t.ReadObject("album");
            var artwork = album?.ReadFirstImageUrl();
            var durationMs = t.ReadInt("duration_ms");
            var previewUrl = t.ReadString("preview_url");
            var externalUrl = t.ReadObject("external_urls")?.ReadString("spotify");
            if (string.IsNullOrWhiteSpace(externalUrl) && !string.IsNullOrWhiteSpace(id))
                externalUrl = $"https://open.spotify.com/track/{id}";

            items.Add(new StreamingHomeItem(
                id,
                title,
                string.IsNullOrWhiteSpace(artists) ? album?.ReadString("name") ?? "" : artists,
                artwork,
                externalUrl,
                string.IsNullOrWhiteSpace(previewUrl) ? null : previewUrl,
                TimeSpan.FromMilliseconds(Math.Max(0, durationMs)),
                TrackCount: 1,
                StreamingJsonHelpers.ParseReleaseYear(album?.ReadString("release_date")),
                StreamingItemKind.Track,
                StreamingProvider.Spotify));
        }

        return items;
    }

    private static string JoinArtistNames(JsonElement element)
    {
        var names = element.ReadArray("artists")
            .Select(a => a.ReadString("name"))
            .Where(n => !string.IsNullOrWhiteSpace(n));
        return string.Join(", ", names);
    }

    public static StreamingAccountProfile? ParsePathfinderProfile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var profile = document.RootElement
            .ReadObject("data")?
            .ReadObject("me")?
            .ReadObject("profile");
        if (profile is not { } p) return null;

        var name = p.ReadString("name");
        if (string.IsNullOrWhiteSpace(name))
            name = p.ReadString("username");
        if (string.IsNullOrWhiteSpace(name)) return null;

        var avatar = SpotifyEntityReader.ReadImage(p.ReadObject("avatar"));
        var username = p.ReadString("username");
        var subtitle = string.IsNullOrWhiteSpace(username) ? "Spotify" : $"Spotify • {username}";
        return new StreamingAccountProfile(StreamingProvider.Spotify, IsSignedIn: true, name, subtitle, avatar);
    }

    public static IReadOnlyList<StreamingHomeSection> ParsePathfinderHomeSections(string json)
    {
        using var document = JsonDocument.Parse(json);
        var sections = new List<StreamingHomeSection>();
        var rawSections = document.RootElement
            .ReadObject("data")?
            .ReadObject("home")?
            .ReadObject("sectionContainer")?
            .ReadObject("sections")?
            .ReadArray("items");

        if (rawSections is null) return sections;

        foreach (var sec in rawSections)
        {
            var data = sec.ReadObject("data");
            var typeName = data?.ReadString("__typename") ?? string.Empty;
            var title = data?.ReadObject("title")?.ReadString("transformedLabel") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title))
                title = string.Equals(typeName, "HomeShortsSectionData", StringComparison.Ordinal) ? "Jump back in" : string.Empty;
            if (string.IsNullOrWhiteSpace(title)) continue;

            var items = new List<StreamingHomeItem>();
            var sectionItems = sec.ReadObject("sectionItems")?.ReadArray("items");
            if (sectionItems is not null)
            {
                foreach (var entry in sectionItems)
                {
                    if (entry.ReadObject("content") is { } wrapper && TryParsePathfinderWrapper(wrapper, out var item))
                        items.Add(item);
                }
            }

            if (items.Count == 0) continue;
            // Skip single-card baseline promo rows once we already have rich shelves.
            if (string.Equals(typeName, "HomeFeedBaselineSectionData", StringComparison.Ordinal) && items.Count == 1 && sections.Count >= 4)
                continue;

            var layout = string.Equals(typeName, "HomeShortsSectionData", StringComparison.Ordinal)
                ? StreamingSectionLayout.Grid
                : StreamingSectionLayout.HorizontalCards;
            var cardSize = string.Equals(typeName, "HomeShortsSectionData", StringComparison.Ordinal)
                ? StreamingCardSize.Small
                : StreamingCardSize.Medium;

            sections.Add(new StreamingHomeSection(title, Subtitle: null, layout, items, cardSize));
            if (sections.Count >= 12) break;
        }

        return sections;
    }

    public static (IReadOnlyList<StreamingHomeItem> Playlists, IReadOnlyList<StreamingHomeItem> Albums, IReadOnlyList<StreamingHomeItem> Artists) ParsePathfinderLibrary(string json)
    {
        using var document = JsonDocument.Parse(json);
        var playlists = new List<StreamingHomeItem>();
        var albums = new List<StreamingHomeItem>();
        var artists = new List<StreamingHomeItem>();

        var rawItems = document.RootElement
            .ReadObject("data")?
            .ReadObject("me")?
            .ReadObject("libraryV3")?
            .ReadArray("items");

        if (rawItems is null) return (playlists, albums, artists);

        foreach (var entry in rawItems)
        {
            if (entry.ReadObject("item") is not { } wrapper) continue;
            if (!TryParsePathfinderWrapper(wrapper, out var item)) continue;

            switch (item.Kind)
            {
                case StreamingItemKind.Playlist:
                    playlists.Add(item);
                    break;
                case StreamingItemKind.Album:
                    albums.Add(item);
                    break;
                case StreamingItemKind.Artist:
                    artists.Add(item);
                    break;
            }
        }

        return (playlists, albums, artists);
    }

    public static IReadOnlyList<StreamingHomeItem> ParsePathfinderLibraryTracks(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StreamingHomeItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        var rawItems = document.RootElement
            .ReadObject("data")?
            .ReadObject("me")?
            .ReadObject("library")?
            .ReadObject("tracks")?
            .ReadArray("items");

        if (rawItems is null) return items;

        foreach (var entry in rawItems)
        {
            var wrapper = entry.ReadObject("track");
            if (wrapper?.ReadObject("data") is not { } data ||
                SpotifyEntityReader.ReadTrack(data, wrapper.Value.ReadString("_uri")) is not { } track) continue;
            if (track.Id.Length == 0 || seenIds.Add(track.Id)) items.Add(track);
        }

        return items;
    }

    // Home and library lists wrap each item in an object that says what it is.
    private static bool TryParsePathfinderWrapper(JsonElement wrapper, out StreamingHomeItem item)
    {
        item = null!;
        if (wrapper.ReadObject("data") is not { } data) return false;
        var uri = wrapper.ReadString("_uri");
        var read = wrapper.ReadString("__typename") switch
        {
            "PlaylistResponseWrapper" => SpotifyEntityReader.ReadPlaylist(data, uri),
            "AlbumResponseWrapper" => SpotifyEntityReader.ReadAlbum(data, uri),
            "ArtistResponseWrapper" => SpotifyEntityReader.ReadArtist(data, uri),
            _ => null
        };
        if (read is null) return false;
        item = read;
        return true;
    }

    internal static string JoinPathfinderArtistNames(JsonElement element)
    {
        var items = element.ReadObject("artists")?.ReadArray("items");
        if (items is null) return string.Empty;
        var names = items
            .Select(a => a.ReadObject("profile")?.ReadString("name") ?? string.Empty)
            .Where(n => !string.IsNullOrWhiteSpace(n));
        return string.Join(", ", names);
    }
}

public static class AppleMusicHomeParser
{
    public static StreamingAccountProfile? ParseSocialProfile(string json, string? storefrontSubtitle = null)
    {
        using var document = JsonDocument.Parse(json);
        var first = document.RootElement.ReadArray("data").FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object)
            first = document.RootElement;

        var attrs = first.ReadObject("attributes");
        if (attrs is not { } a) return null;

        var name = a.ReadString("name");
        if (string.IsNullOrWhiteSpace(name))
            name = a.ReadString("handle");
        if (string.IsNullOrWhiteSpace(name)) return null;

        var handle = a.ReadString("handle");
        var subtitle = !string.IsNullOrWhiteSpace(handle) && !string.Equals(handle, name, StringComparison.Ordinal)
            ? (string.IsNullOrWhiteSpace(storefrontSubtitle) ? handle : $"{handle} · {storefrontSubtitle}")
            : storefrontSubtitle ?? "Apple Music";

        var artworkUrl = a.ReadObject("artwork")?.ReadString("url");
        var avatar = ScaleArtworkUrl(artworkUrl, 200);
        return new StreamingAccountProfile(StreamingProvider.AppleMusic, IsSignedIn: true, name, subtitle, avatar);
    }

    public static string? ParseStorefrontName(string json)
    {
        using var document = JsonDocument.Parse(json);
        var first = document.RootElement.ReadArray("data").FirstOrDefault();
        var name = first.ReadObject("attributes")?.ReadString("name");
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static string? ParseStorefrontId(string json)
    {
        using var document = JsonDocument.Parse(json);
        var first = document.RootElement.ReadArray("data").FirstOrDefault();
        var id = first.ReadString("id");
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    public static IReadOnlyList<StreamingHomeSection> ParseRecommendations(string json, string storefront = "us")
    {
        using var document = JsonDocument.Parse(json);
        var sections = new List<StreamingHomeSection>();

        foreach (var group in document.RootElement.ReadArray("data"))
        {
            var attrs = group.ReadObject("attributes");
            var title = attrs?.ReadObject("title")?.ReadString("stringForDisplay");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var items = new List<StreamingHomeItem>();
            var contents = group.ReadObject("relationships")?.ReadObject("contents");
            if (contents is { } c)
            {
                foreach (var resource in c.ReadArray("data"))
                {
                    if (TryParseAmpResource(resource, out var item, storefront: storefront))
                        items.Add(item);
                }
            }

            if (items.Count == 0) continue;
            var displayKind = attrs?.ReadObject("display")?.ReadString("kind");
            var (layout, cardSize) = ShelfLayout(displayKind, items, sections.Count);
            var reason = attrs?.ReadObject("reason")?.ReadString("stringForDisplay");
            sections.Add(new StreamingHomeSection(title, string.IsNullOrWhiteSpace(reason) ? null : reason, layout, items, cardSize));
        }

        return sections;
    }

    /// <summary>
    /// How Apple Music itself shows a shelf, from its display kind (such as a hero, a cover shelf or a song list). Without
    /// one, the shelf's contents decide: songs make a list, artists small cards, and Apple's first shelf is its large one.
    /// </summary>
    public static (StreamingSectionLayout Layout, StreamingCardSize Size) ShelfLayout(string? displayKind, IReadOnlyList<StreamingHomeItem> items, int index)
    {
        var kind = displayKind ?? string.Empty;
        bool Has(string part) => kind.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Has("Track") || Has("Song")) return (StreamingSectionLayout.TrackList, StreamingCardSize.Small);
        if (Has("Hero")) return (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Large);
        if (Has("Grid")) return (StreamingSectionLayout.Grid, StreamingCardSize.Medium);
        if (Has("Circle") || Has("Artist")) return (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Small);
        if (kind.Length > 0) return (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Medium);

        if (items.All(item => item.Kind == StreamingItemKind.Track)) return (StreamingSectionLayout.TrackList, StreamingCardSize.Small);
        if (items.All(item => item.Kind == StreamingItemKind.Artist)) return (StreamingSectionLayout.HorizontalCards, StreamingCardSize.Small);
        return (StreamingSectionLayout.HorizontalCards, index == 0 ? StreamingCardSize.Large : StreamingCardSize.Medium);
    }

    public static IReadOnlyList<StreamingHomeItem> ParseAmpResources(string json, StreamingItemKind? fallbackKind = null, string storefront = "us")
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StreamingHomeItem>();
        foreach (var resource in document.RootElement.ReadArray("data"))
        {
            if (TryParseAmpResource(resource, out var item, fallbackKind, storefront))
                items.Add(item);
        }
        return items;
    }

    public static IReadOnlyList<StreamingHomeItem> ParseRssChart(string json, StreamingItemKind kind)
    {
        using var document = JsonDocument.Parse(json);
        var feed = document.RootElement.ReadObject("feed");
        if (feed is not { } f) return Array.Empty<StreamingHomeItem>();

        var items = new List<StreamingHomeItem>();
        foreach (var entry in f.ReadArray("results"))
        {
            var id = entry.ReadString("id");
            var title = entry.ReadString("name");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var artist = entry.ReadString("artistName");
            var artwork = ScaleArtworkUrl(entry.ReadString("artworkUrl100"), 600);
            var url = entry.ReadString("url");
            var releaseYear = StreamingJsonHelpers.ParseReleaseYear(entry.ReadString("releaseDate"));

            items.Add(new StreamingHomeItem(
                id,
                title,
                artist,
                artwork,
                string.IsNullOrWhiteSpace(url) ? null : url,
                PreviewUrl: null,
                TimeSpan.Zero,
                TrackCount: kind == StreamingItemKind.Track ? 1 : 0,
                releaseYear,
                kind,
                StreamingProvider.AppleMusic));
        }

        return items;
    }

    internal static bool TryParseAmpResource(JsonElement resource, out StreamingHomeItem item, StreamingItemKind? fallbackKind = null, string storefront = "us")
    {
        var id = resource.ReadString("id");
        var type = resource.ReadString("type");
        var attrs = resource.ReadObject("attributes");
        if (attrs is not { } a)
        {
            item = null!;
            return false;
        }

        var title = a.ReadString("name");
        if (string.IsNullOrWhiteSpace(title))
        {
            item = null!;
            return false;
        }

        // A station plays continuously and a music video is watched wherever it appears, so each keeps its own kind
        // in any shelf.
        var kind = type switch
        {
            "stations" => StreamingItemKind.Station,
            "music-videos" or "library-music-videos" => StreamingItemKind.MusicVideo,
            _ => fallbackKind ?? type switch
            {
                "playlists" or "library-playlists" => StreamingItemKind.Playlist,
                "artists" or "library-artists" => StreamingItemKind.Artist,
                "songs" or "library-songs" => StreamingItemKind.Track,
                _ => StreamingItemKind.Album
            }
        };

        var subtitle = a.ReadString("artistName");
        if (string.IsNullOrWhiteSpace(subtitle))
            subtitle = a.ReadString("curatorName");
        if (string.IsNullOrWhiteSpace(subtitle))
            subtitle = a.ReadObject("editorialNotes")?.ReadString("short") ?? string.Empty;

        var artworkTemplate = a.ReadObject("artwork")?.ReadString("url");
        // A video's picture is a 16:9 frame; everything else has a square cover.
        var artworkUrl = kind == StreamingItemKind.MusicVideo
            ? ScaleArtworkUrl(artworkTemplate, VideoArtworkWidth, VideoArtworkHeight)
            : ScaleArtworkUrl(artworkTemplate, 600);
        var durationMs = a.ReadInt("durationInMillis");
        var trackCount = a.ReadInt("trackCount");
        var playParams = a.ReadObject("playParams");
        var catalogId = playParams?.ReadString("catalogId");
        if (string.IsNullOrWhiteSpace(catalogId))
            catalogId = playParams?.ReadString("globalId");
        var effectiveId = !string.IsNullOrWhiteSpace(catalogId) ? catalogId : id;
        var sf = string.IsNullOrWhiteSpace(storefront) ? "us" : storefront.ToLowerInvariant();
        var url = a.ReadString("url");
        // A library playlist is read from the library by its own id: its global id only reaches the public catalog
        // when the playlist has been published, so a private playlist would have no songs.
        if (string.IsNullOrWhiteSpace(url) && type == "library-playlists" && id.StartsWith("p.", StringComparison.Ordinal))
            url = $"https://music.apple.com/library/playlist/{id}";
        if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(effectiveId))
            url = kind switch
            {
                StreamingItemKind.Station => $"https://music.apple.com/{sf}/station/{effectiveId}",
                StreamingItemKind.Playlist when effectiveId.StartsWith("ra.", StringComparison.Ordinal) => $"https://music.apple.com/{sf}/station/{effectiveId}",
                StreamingItemKind.Playlist => $"https://music.apple.com/{sf}/playlist/{effectiveId}",
                StreamingItemKind.Track => $"https://music.apple.com/{sf}/song/{effectiveId}",
                StreamingItemKind.Artist => $"https://music.apple.com/{sf}/artist/{effectiveId}",
                StreamingItemKind.MusicVideo => AppleMusicLink.MusicVideoUrl(effectiveId, sf),
                _ => $"https://music.apple.com/{sf}/album/{effectiveId}"
            };

        var previewUrl = a.ReadArray("previews").FirstOrDefault().ReadString("url");

        item = new StreamingHomeItem(
            id,
            title,
            subtitle,
            artworkUrl,
            string.IsNullOrWhiteSpace(url) ? null : url,
            string.IsNullOrWhiteSpace(previewUrl) ? null : previewUrl,
            TimeSpan.FromMilliseconds(Math.Max(0, durationMs)),
            trackCount,
            StreamingJsonHelpers.ParseReleaseYear(a.ReadString("releaseDate")),
            kind,
            StreamingProvider.AppleMusic)
        {
            Album = kind == StreamingItemKind.Track ? a.ReadString("albumName") : string.Empty
        };
        return true;
    }

    private const int VideoArtworkWidth = 640;
    private const int VideoArtworkHeight = 360;

    internal static string? ScaleArtworkUrl(string? url, int size) => ScaleArtworkUrl(url, size, size);

    // Apple fits the picture inside the box asked for ("bb"), keeping its shape.
    internal static string? ScaleArtworkUrl(string? url, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return url
            .Replace("{w}", width.ToString(), StringComparison.Ordinal)
            .Replace("{h}", height.ToString(), StringComparison.Ordinal)
            .Replace("{c}", "bb", StringComparison.Ordinal)
            .Replace("{f}", "jpg", StringComparison.Ordinal)
            .Replace("100x100bb", $"{width}x{height}bb", StringComparison.Ordinal)
            .Replace("100x100", $"{width}x{height}", StringComparison.Ordinal);
    }
}
