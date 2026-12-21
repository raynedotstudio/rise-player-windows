using System.Text.Json;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Turns YouTube oEmbed metadata into a clean title and artist so it can be matched against Apple Music.
/// Delegates title/artist normalization to the native Rust core (`rise_core`).
/// </summary>
public static class YouTubeTrackParser
{
    public static (string Title, string Artist, string? ThumbnailUrl) ParseOEmbed(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var title = ReadString(root, "title") ?? "";
            var author = ReadString(root, "author_name") ?? "";
            var thumbnail = ReadString(root, "thumbnail_url");
            var (cleanTitle, cleanArtist) = Normalize(title, author);
            return (cleanTitle, cleanArtist, thumbnail);
        }
        catch (JsonException)
        {
            return ("", "", null);
        }
    }

    public static (string Title, string Artist) Normalize(string title, string author) =>
        RiseCoreNative.NormalizeYouTubeTrack(title, author);

    private static string? ReadString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
