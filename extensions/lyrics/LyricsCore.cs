using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Lyrics;

/// <summary>The song whose lyrics or credits are wanted.</summary>
/// <param name="Path">The song's file, or where it is streamed from.</param>
/// <param name="Seconds">The song's length. 0 when it is not known, and then it is read from the file.</param>
internal sealed record Song(string Path, string Title, string Artist, string Album, int Seconds = 0);

/// <summary>
/// The lyrics logic the player shares with its macOS and Linux versions (<c>native/rise-core/src/lyrics</c>): reading
/// files, asking the online services, and when each line and word is sung. A song nothing is known about answers null.
/// </summary>
internal sealed class LyricsCore(IExtensionHost host)
{
    /// <summary>The lyrics that come with a song: a file next to it, or else its tag. None gives an empty sheet.</summary>
    internal async Task<LyricsSheet> ReadAsync(string path) =>
        Take(await CallAsync("lyrics.read", new() { ["path"] = path }), LyricsJson.Default.LyricsSheet) ?? LyricsSheet.Empty;

    /// <summary>The lyrics of the best of these services that has the song.</summary>
    internal async Task<LyricsSheet?> FindAsync(Song song, IReadOnlyList<string> services) =>
        Take(await AskAsync("lyrics.online", new() { ["song"] = Node(song), ["services"] = LyricsJson.Node(services) }), LyricsJson.Default.LyricsSheet);

    /// <summary>The lyrics one service has, as the lines and the credit other extensions are given.</summary>
    internal Task<JsonElement?> FindFromAsync(string service, Song song) =>
        AskAsync("lyrics.from", new() { ["service"] = service, ["song"] = Node(song) }, replacesLast: false);

    /// <summary>The lines of LRC text, as JSON.</summary>
    internal Task<JsonElement?> ParseAsync(string text) => CallAsync("lyrics.parse", [], text);

    /// <summary>Who made a song: by its file's tags, and by MusicBrainz when <paramref name="online"/> is set.</summary>
    internal async Task<SongPeople> CreditsAsync(Song song, bool online) =>
        Take(await AskAsync("lyrics.credits", new() { ["song"] = Node(song), ["online"] = online }), LyricsJson.Default.SongPeople) ?? SongPeople.None;

    /// <summary>Writes timed lyrics into the tags of a file that has none.</summary>
    internal Task EmbedAsync(string path, string lrc) => CallAsync("lyrics.embed", new() { ["path"] = path, ["lrc"] = lrc });

    private Task<JsonElement?> CallAsync(string method, JsonObject args, string body = "") =>
        RequestAsync("core.call", new() { ["method"] = method, ["args"] = args, ["body"] = body });

    // Only what the panel asks for is replaced by its next song. Other extensions ask about several songs at once.
    private Task<JsonElement?> AskAsync(string method, JsonObject args, bool replacesLast = true) =>
        RequestAsync("core.ask", new() { ["method"] = method, ["args"] = args, ["replacesLast"] = replacesLast });

    private Task<JsonElement?> RequestAsync(string service, JsonObject request) => host.Request(service, LyricsJson.Element(request));

    private static JsonNode? Node(Song song) => JsonSerializer.SerializeToNode(song, LyricsJson.Default.Song);

    private static T? Take<T>(JsonElement? answer, JsonTypeInfo<T> type) where T : class => answer?.Deserialize(type);
}
