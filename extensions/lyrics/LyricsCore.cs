using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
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
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The lyrics that come with a song: a file next to it, or else its tag. None gives an empty sheet.</summary>
    internal async Task<LyricsSheet> ReadAsync(string path) =>
        Take<LyricsSheet>(await CallAsync("lyrics.read", new { path })) ?? LyricsSheet.Empty;

    /// <summary>The lyrics of the best of these services that has the song.</summary>
    internal async Task<LyricsSheet?> FindAsync(Song song, IReadOnlyList<string> services) =>
        Take<LyricsSheet>(await AskAsync("lyrics.online", new { song, services }));

    /// <summary>The lyrics one service has, as the lines and the credit other extensions are given.</summary>
    internal Task<JsonElement?> FindFromAsync(string service, Song song) => AskAsync("lyrics.from", new { service, song }, replacesLast: false);

    /// <summary>The lines of LRC text, as JSON.</summary>
    internal Task<JsonElement?> ParseAsync(string text) => CallAsync("lyrics.parse", new { }, text);

    /// <summary>Who made a song: by its file's tags, and by MusicBrainz when <paramref name="online"/> is set.</summary>
    internal async Task<SongPeople> CreditsAsync(Song song, bool online) =>
        Take<SongPeople>(await AskAsync("lyrics.credits", new { song, online })) ?? SongPeople.None;

    /// <summary>Writes timed lyrics into the tags of a file that has none.</summary>
    internal Task EmbedAsync(string path, string lrc) => CallAsync("lyrics.embed", new { path, lrc });

    private Task<JsonElement?> CallAsync(string method, object args, string body = "") => RequestAsync("core.call", new { method, args, body });

    // Only what the panel asks for is replaced by its next song. Other extensions ask about several songs at once.
    private Task<JsonElement?> AskAsync(string method, object args, bool replacesLast = true) => RequestAsync("core.ask", new { method, args, replacesLast });

    private Task<JsonElement?> RequestAsync(string service, object request) => host.Request(service, JsonSerializer.SerializeToElement(request, Wire));

    private static T? Take<T>(JsonElement? answer) where T : class => answer?.Deserialize<T>(Wire);
}
