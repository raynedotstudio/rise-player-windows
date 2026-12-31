using System;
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
/// The lyrics logic the player shares with its macOS and Linux versions (<c>rise-player-core/rise-core/src/lyrics</c>): reading
/// files, asking the online services, and when each line and word is sung. A song nothing is known about answers null.
/// </summary>
internal sealed class LyricsCore(IExtensionHost host)
{
    // Answers before it returns. It is only asked for the settings, which are a small file.
    private readonly Func<string, JsonElement, string, JsonElement?> now =
        host.Take("core.now") as Func<string, JsonElement, string, JsonElement?> ?? throw new InvalidOperationException("The player is too old for this extension.");

    internal LyricsSettings Settings => Take(now("lyrics.settings", LyricsJson.Element(new() { ["folder"] = host.DataFolder }), ""), LyricsJson.Default.LyricsSettings)!;

    /// <param name="changes">New values by name. Null puts everything back to what is usual.</param>
    internal LyricsSettingsChange Change(JsonNode? changes) =>
        Take(now("lyrics.changeSettings", LyricsJson.Element(new() { ["folder"] = host.DataFolder, ["changes"] = changes }), ""), LyricsJson.Default.LyricsSettingsChange)!;

    /// <summary>The families of the fonts there are, as JSON, and the weights of one, each with a "name" and a "weight".</summary>
    internal async Task<(JsonElement? Families, JsonElement? Weights)> FontsAsync(string family) =>
        (await CallAsync("fonts.families", []), await CallAsync("fonts.weights", new() { ["family"] = family }));

    /// <summary>The lyrics that come with a song: a file next to it, or else its tag.</summary>
    internal async Task<OwnLyrics> ReadAsync(Song song, LyricsSettings settings) =>
        Take(await CallAsync("lyrics.own", new() { ["path"] = song.Path, ["title"] = song.Title, ["settings"] = Node(settings) }), LyricsJson.Default.OwnLyrics)!;

    /// <summary>Those words in one line, as a string. Null when there are none.</summary>
    internal Task<JsonElement?> WordsAsync(string path) => CallAsync("lyrics.words", new() { ["path"] = path });

    /// <summary>The lyrics the services have. They are also written into the song's file, when the settings say so.</summary>
    internal async Task<LyricsSheet?> FindAsync(Song song, LyricsSettings settings) =>
        Take(await AskAsync("lyrics.find", new() { ["song"] = Node(song), ["settings"] = Node(settings) }), LyricsJson.Default.LyricsSheet);

    /// <summary>The lyrics one service has, as the lines and the credit other extensions are given.</summary>
    internal Task<JsonElement?> FindFromAsync(string service, Song song) =>
        AskAsync("lyrics.from", new() { ["service"] = service, ["song"] = Node(song) }, replacesLast: false);

    /// <summary>The lines of LRC text, as JSON.</summary>
    internal Task<JsonElement?> ParseAsync(string text) => CallAsync("lyrics.parse", [], text);

    /// <summary>Who made a song: by its file's tags, and by MusicBrainz when <paramref name="online"/> is set.</summary>
    internal async Task<SongPeople> CreditsAsync(Song song, bool online) =>
        Take(await AskAsync("lyrics.credits", new() { ["song"] = Node(song), ["online"] = online }), LyricsJson.Default.SongPeople) ?? SongPeople.None;

    private Task<JsonElement?> CallAsync(string method, JsonObject args, string body = "") =>
        RequestAsync("core.call", new() { ["method"] = method, ["args"] = args, ["body"] = body });

    // Only what the panel asks for is replaced by its next song. Other extensions ask about several songs at once.
    private Task<JsonElement?> AskAsync(string method, JsonObject args, bool replacesLast = true) =>
        RequestAsync("core.ask", new() { ["method"] = method, ["args"] = args, ["replacesLast"] = replacesLast });

    private Task<JsonElement?> RequestAsync(string service, JsonObject request) => host.Request(service, LyricsJson.Element(request));

    private static JsonNode? Node(Song song) => JsonSerializer.SerializeToNode(song, LyricsJson.Default.Song);

    private static JsonNode? Node(LyricsSettings settings) => JsonSerializer.SerializeToNode(settings, LyricsJson.Default.LyricsSettings);

    private static T? Take<T>(JsonElement? answer, JsonTypeInfo<T> type) where T : class => answer?.Deserialize(type);
}
