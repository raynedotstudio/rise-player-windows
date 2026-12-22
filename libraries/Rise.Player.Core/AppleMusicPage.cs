using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rise.App.Player;

/// <summary>
/// What an artist's or album's public Apple Music page says that the app shows. One page answers everything, so it is
/// read once and this is kept in its place: the page is close to a megabyte, and this about a kilobyte.
/// </summary>
public sealed record AppleMusicPage
{
    /// <summary>A page that says nothing of use, or an artist or album Apple Music does not have.</summary>
    public static AppleMusicPage Empty { get; } = new();

    /// <summary>The address of the artist's photo, with places for its size, crop and format.</summary>
    public string? PhotoTemplate { get; init; }

    /// <summary>The address of the artist's name drawn as a logo, in the same form.</summary>
    public string? LogoTemplate { get; init; }

    /// <summary>The HLS playlist of the motion artwork; the wide one when the page has several.</summary>
    public Uri? Video { get; init; }

    /// <summary>Apple's background colour for the page, as 0xRRGGBB.</summary>
    public int? Background { get; init; }

    public string? Bio { get; init; }

    public string? AlbumNotes { get; init; }

    public IReadOnlyList<string> SimilarArtists { get; init; } = [];

    [JsonIgnore]
    public bool HasHero => Video is not null || Background is not null;

    public Uri? PhotoUrl(int size) => Fill(PhotoTemplate, size, size, "cc", "jpg");

    public Uri? LogoUrl(int width, int height) => Fill(LogoTemplate, width, height, "bb", "png");

    private static Uri? Fill(string? template, int width, int height, string crop, string format) =>
        template is not null && Uri.TryCreate(template
            .Replace("{w}", width.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{h}", height.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{c}", crop, StringComparison.Ordinal)
            .Replace("{f}", format, StringComparison.Ordinal), UriKind.Absolute, out var uri)
            ? uri
            : null;
}

/// <summary>Reads an Apple Music page's embedded data.</summary>
public static class AppleMusicPageParser
{
    private const string SimilarArtistsTitle = "Similar Artists";

    /// <summary>The page's details; null when the HTML carries no readable data.</summary>
    public static AppleMusicPage? Parse(ReadOnlyMemory<byte> html)
    {
        if (ServerData(html) is not { } data) return null;
        try
        {
            using var document = JsonDocument.Parse(data);
            var reader = new Reader();
            reader.Visit(document.RootElement);
            return reader.ToPage();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The JSON a page is drawn from. Read as bytes, since the page as text would be a couple of megabytes to throw away.
    internal static ReadOnlyMemory<byte>? ServerData(ReadOnlyMemory<byte> html)
    {
        var start = html.Span.IndexOf("id=\"serialized-server-data\">"u8);
        if (start < 0) return null;
        var data = html[(start + "id=\"serialized-server-data\">"u8.Length)..];
        var end = data.Span.IndexOf("</script>"u8);
        return end < 0 ? null : data[..end];
    }

    // Walks the data once, keeping the first of each thing. Apple moves these around between page versions, so they
    // are found by name wherever they are.
    private sealed class Reader
    {
        private readonly List<string> similar = [];
        private string? photo, logo, bio, notes;
        private Uri? wideVideo, video;
        private int? wideBackground, backdrop;

        public AppleMusicPage ToPage() => new()
        {
            PhotoTemplate = photo,
            LogoTemplate = logo,
            Video = wideVideo ?? video,
            // The wide video's own colour matches it best.
            Background = wideBackground ?? backdrop,
            Bio = bio,
            AlbumNotes = notes,
            SimilarArtists = similar.ToArray(),
        };

        public void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Visit(item);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object) return;

            foreach (var property in element.EnumerateObject()) Take(property.Name, property.Value);
            if (similar.Count == 0 && IsSimilarArtistsShelf(element)) TakeSimilarArtists(element);
            foreach (var property in element.EnumerateObject()) Visit(property.Value);
        }

        private void Take(string name, JsonElement value)
        {
            switch (name)
            {
                case "circleArtwork": photo ??= Template(value); break;
                case "artistLogo": logo ??= Template(value); break;
                case "bio": bio ??= Text(value); break;
                case "paragraphText": notes ??= Text(value); break;
                case "videoArtwork": video ??= PlayableUrl(value); break;
                case "colorBackdropArtwork": backdrop ??= BackgroundColour(value); break;
                case "wideVideoArtwork":
                    wideVideo ??= PlayableUrl(value);
                    wideBackground ??= BackgroundColour(value);
                    break;
            }
        }

        private void TakeSimilarArtists(JsonElement shelf)
        {
            if (!shelf.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return;
            foreach (var item in items.EnumerateArray())
            {
                if (TitleOf(item) is { } name && !similar.Contains(name)) similar.Add(name);
            }
        }
    }

    // The shelf's title is on its header, or on the item the header holds.
    private static bool IsSimilarArtistsShelf(JsonElement shelf) =>
        Property(shelf, "header") is { } header &&
        string.Equals(Text(Property(header, "title")) ?? (Property(header, "item") is { } item ? TitleOf(item) : null),
            SimilarArtistsTitle, StringComparison.OrdinalIgnoreCase);

    private static string? TitleOf(JsonElement item) =>
        Text(Property(item, "title")) ?? (Property(item, "titleLink") is { } link ? Text(Property(link, "title")) : null);

    private static string? Template(JsonElement artwork) =>
        Property(artwork, "dictionary") is { } dictionary ? Text(Property(dictionary, "url")) : null;

    private static Uri? PlayableUrl(JsonElement element) =>
        First(element, static (_, value) =>
            Text(value) is { } text &&
            (text.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || text.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null);

    // Apple writes colours as six hex digits without a #.
    private static int? BackgroundColour(JsonElement element) =>
        First(element, static (name, value) =>
            name == "bgColor" && Text(value) is { Length: 6 } hex &&
            int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb) ? (object)rgb : null) as int?;

    // The first value beneath the element that read gives an answer for.
    private static T? First<T>(JsonElement element, Func<string, JsonElement, T?> read) where T : class
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if ((read(property.Name, property.Value) ?? First(property.Value, read)) is { } found) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (First(item, read) is { } found) return found;
            }
        }
        return null;
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } found ? found : null;
}
