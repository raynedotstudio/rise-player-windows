using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// Reads searches, artist pages and album songs from the Apple Music catalog API. Every item is read by the mapping
/// the streaming home uses, so it is the same item wherever it is listed. No I/O.
/// </summary>
public static class AppleMusicCatalogParser
{
    /// <summary>
    /// The results of a <c>catalog/{storefront}/search</c> response. Songs and videos the storefront lists but cannot
    /// play are left out.
    /// </summary>
    public static StreamingSearchResults ParseSearch(string json, string storefront) => Parse(json, StreamingSearchResults.Empty, root =>
    {
        var results = root.ReadObject("results");
        IReadOnlyList<StreamingHomeItem> Read(string type) => ReadItems(results?.ReadObject(type), storefront);
        return new StreamingSearchResults
        {
            Songs = Read("songs"),
            Albums = Read("albums"),
            Artists = Read("artists"),
            Videos = Read("music-videos"),
            Playlists = Read("playlists"),
        };
    });

    /// <summary>
    /// The views of an artist read with <c>?views=…</c>, by view name (<c>top-songs</c>, say), each with the address of
    /// its next page. Null when the response holds no artist.
    /// </summary>
    public static IReadOnlyDictionary<string, StreamingItemPage>? ParseArtistViews(string json, string storefront) =>
        Parse<IReadOnlyDictionary<string, StreamingItemPage>?>(json, null, root =>
        {
            var artist = root.ReadArray("data").FirstOrDefault();
            if (artist.ValueKind != JsonValueKind.Object) return null;
            var pages = new Dictionary<string, StreamingItemPage>(StringComparer.Ordinal);
            if (artist.ReadObject("views") is { } views)
            {
                foreach (var view in views.EnumerateObject()) pages[view.Name] = ReadPage(view.Value, storefront);
            }
            return pages;
        });

    /// <summary>One further page of a view or list.</summary>
    public static StreamingItemPage ParsePage(string json, string storefront) =>
        Parse(json, StreamingItemPage.Empty, root => ReadPage(root, storefront));

    /// <summary>The songs of each album in a <c>catalog/{storefront}/albums?ids=…</c> response, by album id.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<StreamingHomeItem>> ParseAlbumSongs(string json, string storefront) =>
        Parse<IReadOnlyDictionary<string, IReadOnlyList<StreamingHomeItem>>>(json, new Dictionary<string, IReadOnlyList<StreamingHomeItem>>(), root =>
        {
            var albums = new Dictionary<string, IReadOnlyList<StreamingHomeItem>>(StringComparer.Ordinal);
            foreach (var album in root.ReadArray("data"))
            {
                // A deluxe album can list its videos among its songs; they have a section of their own.
                albums[album.ReadString("id")] = ReadItems(album.ReadObject("relationships")?.ReadObject("tracks"), storefront)
                    .Where(item => item.Kind == StreamingItemKind.Track)
                    .ToArray();
            }
            return albums;
        });

    private static StreamingItemPage ReadPage(JsonElement list, string storefront)
    {
        var next = list.ReadString("next");
        return new StreamingItemPage(ReadItems(list, storefront), string.IsNullOrWhiteSpace(next) ? null : next);
    }

    private static IReadOnlyList<StreamingHomeItem> ReadItems(JsonElement? list, string storefront)
    {
        var items = new List<StreamingHomeItem>();
        foreach (var resource in list?.ReadArray("data") ?? [])
        {
            if (AppleMusicHomeParser.TryParseAmpResource(resource, out var item, storefront: storefront) && CanPlay(resource, item))
                items.Add(item);
        }
        return items;
    }

    // A song without play parameters is not available in the storefront. A music video never needs them: it plays
    // from wherever it is found.
    private static bool CanPlay(JsonElement resource, StreamingHomeItem item) =>
        item.Kind != StreamingItemKind.Track || resource.ReadObject("attributes")?.ReadObject("playParams") is not null;

    private static T Parse<T>(string json, T fallback, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return read(document.RootElement);
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
