using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Rise.App.Player;

public enum SpotifyLinkKind
{
    Track,
    Album,
    Artist,
    Playlist
}

public readonly record struct SpotifyLink(SpotifyLinkKind Kind, string Id);

/// <summary>
/// Pure parsing for Spotify share links and the JSON embedded in Spotify embed pages.
/// No network access, so every rule can be unit tested.
/// </summary>
public static class SpotifyLinkParser
{
    private const string EmbedPrefix = "https://open.spotify.com/embed/";

    public static bool IsSpotifyUrl(string url) => TryParseUrl(url, out _);

    public static bool TryParseUrl(string url, out SpotifyLink link)
    {
        link = default;
        if (!Rise.Library.Native.RiseCoreNative.TryParseSpotifyUrl(url, out var kindByte, out var id))
            return false;
        link = new SpotifyLink((SpotifyLinkKind)kindByte, id);
        return true;
    }

    public static string EmbedUrl(SpotifyLink link) =>
        $"{EmbedPrefix}{link.Kind.ToString().ToLowerInvariant()}/{link.Id}";

    /// <summary>
    /// Reads the track list carried by a Spotify embed page. Returns an empty list when the page has no readable data.
    /// </summary>
    public static IReadOnlyList<MusicTrack> ParseEmbedHtml(string html)
    {
        var json = ExtractNextData(html);
        return json is null ? Array.Empty<MusicTrack>() : ParseEntityJson(json);
    }

    public static IReadOnlyList<MusicTrack> ParseEntityJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("props", out var props) ||
                !props.TryGetProperty("pageProps", out var pageProps) ||
                !pageProps.TryGetProperty("state", out var state) ||
                !state.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("entity", out var entity))
                return Array.Empty<MusicTrack>();

            return ParseEntity(entity);
        }
        catch (JsonException)
        {
            return Array.Empty<MusicTrack>();
        }
    }

    internal static string? ExtractNextData(string html)
    {
        const string marker = "id=\"__NEXT_DATA__\"";
        var markerIndex = html.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0) return null;
        var open = html.IndexOf('>', markerIndex);
        if (open < 0) return null;
        var close = html.IndexOf("</script>", open + 1, StringComparison.OrdinalIgnoreCase);
        return close < 0 ? null : html[(open + 1)..close];
    }

    private static IReadOnlyList<MusicTrack> ParseEntity(JsonElement entity)
    {
        var type = ReadString(entity, "type") ?? "";
        var album = ReadString(entity, "name") ?? ReadString(entity, "title") ?? "";
        var entityArtist = ReadString(entity, "subtitle") ?? ReadArtists(entity);
        var artwork = FindLargestArtwork(entity);
        var tracks = new List<MusicTrack>();

        if (entity.TryGetProperty("trackList", out var trackList) && trackList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in trackList.EnumerateArray())
            {
                var title = ReadString(item, "title") ?? ReadString(item, "name");
                if (string.IsNullOrWhiteSpace(title)) continue;
                var artist = ReadString(item, "subtitle");
                if (string.IsNullOrWhiteSpace(artist)) artist = ReadArtists(item);
                if (string.IsNullOrWhiteSpace(artist)) artist = entityArtist ?? "";
                // Playlist rows do not carry an album name, so only album embeds share their name across tracks.
                var isAlbum = type.Equals("album", StringComparison.OrdinalIgnoreCase);
                tracks.Add(new MusicTrack(
                    title.Trim(),
                    artist.Trim(),
                    isAlbum ? album : "",
                    FindLargestArtwork(item) ?? artwork,
                    ReadPreviewUrl(item),
                    ReadDuration(item)));
            }
        }
        else if (type.Equals("track", StringComparison.OrdinalIgnoreCase) || ReadString(entity, "id") is not null)
        {
            var title = ReadString(entity, "title") ?? ReadString(entity, "name");
            if (!string.IsNullOrWhiteSpace(title))
            {
                tracks.Add(new MusicTrack(
                    title.Trim(),
                    (entityArtist ?? "").Trim(),
                    ReadAlbumName(entity) ?? "",
                    artwork,
                    ReadPreviewUrl(entity),
                    ReadDuration(entity)));
            }
        }

        return tracks;
    }

    private static string? ReadAlbumName(JsonElement entity) =>
        entity.TryGetProperty("albumOfTrack", out var album) ? ReadString(album, "name") : null;

    private static string? ReadArtists(JsonElement item)
    {
        if (!item.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array) return null;
        var names = new List<string>();
        foreach (var artist in artists.EnumerateArray())
        {
            var name = ReadString(artist, "name") ?? ReadString(artist, "title");
            if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
        }
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    private static string? ReadPreviewUrl(JsonElement item)
    {
        if (!item.TryGetProperty("audioPreview", out var preview)) return null;
        if (preview.ValueKind == JsonValueKind.String) return preview.GetString();
        return ReadString(preview, "url");
    }

    private static TimeSpan ReadDuration(JsonElement item)
    {
        if (!item.TryGetProperty("duration", out var duration)) return TimeSpan.Zero;
        if (duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var ms)) return TimeSpan.FromMilliseconds(ms);
        if (duration.ValueKind == JsonValueKind.Object &&
            duration.TryGetProperty("totalMilliseconds", out var total) && total.TryGetDouble(out ms))
            return TimeSpan.FromMilliseconds(ms);
        return TimeSpan.Zero;
    }

    // Spotify embeds list artwork as a set of image URLs at different sizes. Pick the largest one.
    private static string? FindLargestArtwork(JsonElement element)
    {
        string? best = null;
        var bestWidth = -1;
        Visit(element, depth: 0);
        return best;

        void Visit(JsonElement node, int depth)
        {
            if (depth > 8) return;
            switch (node.ValueKind)
            {
                case JsonValueKind.Object:
                    if (TryReadImage(node, out var url, out var width) && width > bestWidth)
                    {
                        best = url;
                        bestWidth = width;
                    }
                    foreach (var property in node.EnumerateObject()) Visit(property.Value, depth + 1);
                    break;
                case JsonValueKind.Array:
                    foreach (var child in node.EnumerateArray()) Visit(child, depth + 1);
                    break;
            }
        }
    }

    private static bool TryReadImage(JsonElement node, out string? url, out int width)
    {
        url = ReadString(node, "url");
        width = node.TryGetProperty("maxWidth", out var maxWidth) && maxWidth.TryGetInt32(out var max) ? max
            : node.TryGetProperty("width", out var w) && w.TryGetInt32(out var value) ? value
            : 0;
        if (url is null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        // Only collect image fields, not unrelated links such as uri or external URLs.
        var isImage = node.TryGetProperty("maxHeight", out _) || node.TryGetProperty("width", out _) ||
                      node.TryGetProperty("height", out _) || url.Contains("spotifycdn.com", StringComparison.OrdinalIgnoreCase) ||
                      url.Contains("scdn.co", StringComparison.OrdinalIgnoreCase);
        return isImage;
    }

    private static string? ReadString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
