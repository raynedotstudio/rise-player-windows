using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>One page of songs from the Apple Music API, and the relative path of the next page when there is one.</summary>
public sealed record AppleMusicTrackPage(IReadOnlyList<MusicTrack> Tracks, string? Next)
{
    public static AppleMusicTrackPage Empty { get; } = new(Array.Empty<MusicTrack>(), null);
}

/// <summary>What one catalog album request tells the album page: the album's first artist and its music videos.</summary>
public sealed record AppleMusicCatalogAlbum(string? ArtistId, IReadOnlyList<StreamingHomeItem> Videos);

/// <summary>
/// Pure parsing for Apple Music API (<c>/v1/catalog</c> and <c>/v1/me/library</c>) song lists. No I/O.
/// </summary>
public static partial class AppleMusicApiParser
{
    private const int ArtworkSize = 600;

    /// <summary>
    /// Reads the songs in a resource list. Music videos and entries without a name are skipped.
    /// A song with play parameters gets an <see cref="MusicTrack.AppleMusicId"/> (its catalog id when it has one),
    /// so Apple Music can play it; one without (unavailable in the storefront) can still be matched elsewhere.
    /// </summary>
    public static AppleMusicTrackPage ParseTracks(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var tracks = new List<MusicTrack>();
            foreach (var resource in root.ReadArray("data"))
            {
                if (TryParseSong(resource) is { } track)
                    tracks.Add(track);
            }
            var next = root.ReadString("next");
            return new AppleMusicTrackPage(tracks, string.IsNullOrWhiteSpace(next) ? null : next);
        }
        catch (JsonException)
        {
            return AppleMusicTrackPage.Empty;
        }
    }

    /// <summary>
    /// Reads a playlist resource (catalog or library). The description is the playlist's own text, or Apple's
    /// editorial notes for a curated playlist, as plain text. Null when the response has no named playlist.
    /// </summary>
    public static StreamingPlaylistDetails? ParsePlaylist(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var resource = document.RootElement.ReadArray("data").FirstOrDefault();
            if (resource.ReadObject("attributes") is not { } attributes) return null;
            var name = attributes.ReadString("name");
            if (string.IsNullOrWhiteSpace(name)) return null;

            var description = FirstText(
                attributes.ReadObject("description")?.ReadString("standard"),
                attributes.ReadObject("description")?.ReadString("short"),
                attributes.ReadObject("editorialNotes")?.ReadString("standard"),
                attributes.ReadObject("editorialNotes")?.ReadString("short"));
            return new StreamingPlaylistDetails(
                name,
                attributes.ReadString("curatorName"),
                PlainText(description),
                AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a radio station resource as the single endless item that plays it. Null when the response has no
    /// named station.
    /// </summary>
    public static MusicTrack? ParseStation(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var resource = document.RootElement.ReadArray("data").FirstOrDefault();
            var id = resource.ReadString("id");
            if (!AppleMusicTrackUri.IsStationId(id) || resource.ReadObject("attributes") is not { } attributes) return null;
            var name = attributes.ReadString("name");
            if (string.IsNullOrWhiteSpace(name)) return null;
            return new MusicTrack(
                name,
                "Apple Music Radio",
                "",
                AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
                null,
                TimeSpan.Zero)
            {
                AppleMusicId = id
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads one page of an artist's albums (catalog <c>albums</c> resources).</summary>
    public static (IReadOnlyList<CatalogAlbum> Albums, string? Next) ParseAlbums(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var albums = new List<CatalogAlbum>();
            foreach (var resource in root.ReadArray("data"))
            {
                if (TryReadAlbum(resource) is { } album) albums.Add(album);
            }
            var next = root.ReadString("next");
            return (albums, string.IsNullOrWhiteSpace(next) ? null : next);
        }
        catch (JsonException)
        {
            return (Array.Empty<CatalogAlbum>(), null);
        }
    }

    /// <summary>
    /// The album and first artist of a song read with <c>include=albums,artists</c>, or of an album read with
    /// <c>include=artists</c>. A song whose album is listed without its details still gives the album, from the
    /// song's own album name and link. Null when the response names neither.
    /// </summary>
    public static StreamingItemOrigin? ParseOrigin(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var resource = document.RootElement.ReadArray("data").FirstOrDefault();
            if (resource.ReadObject("attributes") is not { } attributes) return null;
            var relationships = resource.ReadObject("relationships");

            var album = resource.ReadString("type") == "albums"
                ? TryReadAlbum(resource)
                : TryReadAlbum(FirstRelated(relationships, "albums")) ?? AlbumOfSong(attributes);

            // The related artist is the main artist alone; the item's own artist name can list several.
            var related = FirstRelated(relationships, "artists");
            var artistId = related.ReadString("id");
            var artistName = related.ReadObject("attributes")?.ReadString("name");
            if (string.IsNullOrWhiteSpace(artistName)) artistName = attributes.ReadString("artistName");
            var artist = AppleMusicLink.IsNumeric(artistId) && !string.IsNullOrWhiteSpace(artistName)
                ? new StreamingArtistRef(StreamingProvider.AppleMusic, artistId, artistName.Trim())
                : null;

            return album is null && artist is null ? null : new StreamingItemOrigin(album, artist);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement FirstRelated(JsonElement? relationships, string name) =>
        relationships?.ReadObject(name)?.ReadArray("data").FirstOrDefault() ?? default;

    private static CatalogAlbum? TryReadAlbum(JsonElement resource)
    {
        if (resource.ReadString("type") != "albums" || resource.ReadObject("attributes") is not { } attributes) return null;
        var title = attributes.ReadString("name");
        var url = attributes.ReadString("url");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url)) return null;
        return new CatalogAlbum(
            resource.ReadString("id"),
            title.Trim(),
            attributes.ReadString("artistName").Trim(),
            url,
            AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
            StreamingJsonHelpers.ParseReleaseYear(attributes.ReadString("releaseDate")),
            attributes.ReadInt("trackCount"))
        {
            // Apple marks singles, and names EPs and singles in the title.
            IsSingle = ReadBool(attributes, "isSingle") ||
                       title.EndsWith(" - Single", StringComparison.OrdinalIgnoreCase) ||
                       title.EndsWith(" - EP", StringComparison.OrdinalIgnoreCase),
            IsClean = attributes.ReadString("contentRating") == "clean",
        };
    }

    // A song's link is its album's link with the song added as ?i=, so the album can be read from the song alone.
    private static CatalogAlbum? AlbumOfSong(JsonElement attributes)
    {
        var title = attributes.ReadString("albumName");
        var url = attributes.ReadString("url");
        var query = url.IndexOf('?');
        if (query >= 0) url = url[..query];
        if (string.IsNullOrWhiteSpace(title) || !AppleMusicLink.TryParse(url, out var link) || link.Kind != AppleMusicLinkKind.Album)
            return null;
        return new CatalogAlbum(
            link.Id,
            title.Trim(),
            attributes.ReadString("artistName").Trim(),
            url,
            AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
            StreamingJsonHelpers.ParseReleaseYear(attributes.ReadString("releaseDate")),
            TrackCount: 0);
    }

    /// <summary>The catalog ids of the resources in a list response (such as an artist's similar artists), in order.</summary>
    public static IReadOnlyList<string> ParseResourceIds(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ReadArray("data")
                .Select(resource => resource.ReadString("id"))
                .Where(AppleMusicLink.IsNumeric)
                .ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// The first artist of a resource read with <c>include=artists</c> (an album or a song); null when it lists none.
    /// </summary>
    public static string? ParseAlbumArtistId(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return FirstArtistId(document.RootElement.ReadArray("data").FirstOrDefault());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FirstArtistId(JsonElement resource)
    {
        if (resource.ValueKind != JsonValueKind.Object) return null;
        var id = FirstRelated(resource.ReadObject("relationships"), "artists").ReadString("id");
        return AppleMusicLink.IsNumeric(id) ? id : null;
    }

    /// <summary>
    /// An album read with <c>include=artists&amp;views=related-videos</c>: its first artist and the music videos Apple
    /// lists for it, either of which may be missing. Null when the response holds no album.
    /// </summary>
    public static AppleMusicCatalogAlbum? ParseCatalogAlbum(string json, string storefront)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var album = document.RootElement.ReadArray("data").FirstOrDefault();
            if (album.ValueKind != JsonValueKind.Object) return null;
            var videos = album.ReadObject("views")?.ReadObject("related-videos")?.ReadArray("data") ?? Enumerable.Empty<JsonElement>();
            return new AppleMusicCatalogAlbum(FirstArtistId(album), ReadMusicVideos(videos, storefront));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The music videos in a resource list, in order: a <c>music-videos</c> response, or one page of an artist's or
    /// album's videos. Anything else in the list is skipped, as is a video with no name or catalog id.
    /// </summary>
    public static IReadOnlyList<StreamingHomeItem> ParseMusicVideos(string json, string storefront)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return ReadMusicVideos(document.RootElement.ReadArray("data"), storefront);
        }
        catch (JsonException)
        {
            return Array.Empty<StreamingHomeItem>();
        }
    }

    // Every music video is read by the one mapping the streaming home uses, so a video is the same item wherever it
    // is listed.
    private static IReadOnlyList<StreamingHomeItem> ReadMusicVideos(IEnumerable<JsonElement> resources, string storefront)
    {
        var videos = new List<StreamingHomeItem>();
        foreach (var resource in resources)
        {
            if (AppleMusicHomeParser.TryParseAmpResource(resource, out var item, storefront: storefront) &&
                item.Kind == StreamingItemKind.MusicVideo && AppleMusicLink.IsNumeric(item.Id) && item.ExternalUrl is not null)
                videos.Add(item);
        }
        return videos;
    }

    /// <summary>
    /// The catalog id of the album with this title by this artist in an album search; null when none matches. The
    /// album with exactly this title wins; failing that, the first other edition of it ("Deluxe", "Remastered"),
    /// since Apple lists an album's videos with every edition. The artist must be one the album credits.
    /// </summary>
    public static string? ParseAlbumSearch(string json, string albumTitle, string artistName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var albums = document.RootElement.ReadObject("results")?.ReadObject("albums")?.ReadArray("data") ?? Enumerable.Empty<JsonElement>();
            string? edition = null;
            foreach (var album in albums)
            {
                var id = album.ReadString("id");
                if (!AppleMusicLink.IsNumeric(id) || album.ReadObject("attributes") is not { } attributes) continue;
                var title = attributes.ReadString("name");
                if (!AlbumIdentity.ShareAnArtist(attributes.ReadString("artistName"), artistName)) continue;
                if (string.Equals(title.Trim(), albumTitle.Trim(), StringComparison.OrdinalIgnoreCase)) return id;
                if (edition is null && AlbumEditions.AreSameAlbum(title, albumTitle)) edition = id;
            }
            return edition;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The catalog id of the artist named exactly <paramref name="name"/> in an artist search; null when none matches.</summary>
    public static string? ParseArtistSearch(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var artists = document.RootElement.ReadObject("results")?.ReadObject("artists")?.ReadArray("data") ?? Enumerable.Empty<JsonElement>();
            foreach (var artist in artists)
            {
                var id = artist.ReadString("id");
                var artistName = artist.ReadObject("attributes")?.ReadString("name");
                if (AppleMusicLink.IsNumeric(id) && string.Equals(artistName?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return id;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ReadBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string FirstText(params string?[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value)) return value;
        return "";
    }

    // Editorial notes carry light HTML (<b>, <i>, <br />); the page shows them as text.
    private static string PlainText(string html)
    {
        var text = HtmlTag().Replace(LineBreakTag().Replace(html, "\n"), "");
        return WebUtility.HtmlDecode(text).Trim();
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    private static MusicTrack? TryParseSong(JsonElement resource)
    {
        var type = resource.ReadString("type");
        if (type is not ("songs" or "library-songs")) return null;
        if (resource.ReadObject("attributes") is not { } attributes) return null;

        var title = attributes.ReadString("name");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var previewUrl = attributes.ReadArray("previews").FirstOrDefault().ReadString("url");
        return new MusicTrack(
            title,
            attributes.ReadString("artistName"),
            attributes.ReadString("albumName"),
            AppleMusicHomeParser.ScaleArtworkUrl(attributes.ReadObject("artwork")?.ReadString("url"), ArtworkSize),
            string.IsNullOrWhiteSpace(previewUrl) ? null : previewUrl,
            TimeSpan.FromMilliseconds(Math.Max(0, attributes.ReadInt("durationInMillis"))))
        {
            AppleMusicId = PlayableId(resource.ReadString("id"), attributes.ReadObject("playParams"))
        };
    }

    // Catalog ids play for every subscriber; a library id is used only for the user's own uploads.
    private static string? PlayableId(string resourceId, JsonElement? playParams)
    {
        if (playParams is not { } p) return null;
        var catalogId = p.ReadString("catalogId");
        if (AppleMusicLink.IsNumeric(catalogId)) return catalogId;
        var id = p.ReadString("id");
        if (string.IsNullOrWhiteSpace(id)) id = resourceId;
        return AppleMusicTrackUri.IsSongId(id) ? id : null;
    }
}
