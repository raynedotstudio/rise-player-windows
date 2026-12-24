using System.Text.Json;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Amm;

/// <summary>The metadata of a file. Lists are joined with "; ", and numbers are 0 when there is none.</summary>
public sealed record TagDetails(
    string Title,
    string Subtitle,
    string Artist,
    string Album,
    string AlbumArtist,
    string Composers,
    string Conductor,
    string Genres,
    string Grouping,
    string Copyright,
    string Comment,
    string Lyrics,
    uint Year,
    uint Track,
    uint TrackCount,
    uint Disc,
    uint DiscCount,
    uint BeatsPerMinute,
    double? Rating,
    byte[]? Artwork,
    long DurationMs,
    int Kbps);

/// <summary>
/// The editing of tags the player shares with its macOS and Linux versions (<c>native/rise-core/src/media/details</c>).
/// It knows the usual sound files, and only touches what an edit changes.
/// </summary>
public sealed class TagCore(IExtensionHost host)
{
    /// <summary>Null when the core cannot read this kind of file.</summary>
    public async Task<TagDetails?> ReadAsync(string path) =>
        await CallAsync("tags.read", new { path }).ConfigureAwait(false) is { ValueKind: JsonValueKind.Object } details
            ? details.Deserialize<TagDetails>(AmmJson.Options)
            : null;

    /// <summary>False, with the file as it was, when the core cannot write this kind of file. Throws when writing fails.</summary>
    public async Task<bool> WriteAsync(MediaTagUpdate update) => IsTrue(await CallAsync("tags.write", new
    {
        path = update.Path,
        edit = new
        {
            update.Title,
            update.Subtitle,
            update.Artist,
            update.Album,
            update.AlbumArtist,
            update.Composers,
            update.Conductor,
            update.Genres,
            update.Grouping,
            update.Copyright,
            update.Comment,
            Lyrics = update.LyricsChanged ? update.Lyrics ?? "" : null,
            update.Year,
            update.Track,
            update.TrackCount,
            update.Disc,
            update.DiscCount,
            update.BeatsPerMinute,
            update.Rating,
            Artwork = update.ArtworkChanged ? update.Artwork : null,
        },
    }).ConfigureAwait(false));

    /// <summary>False, with the destination as it was, when the core cannot do this with either file.</summary>
    public async Task<bool> CopyAsync(string source, string destination) =>
        IsTrue(await CallAsync("tags.copy", new { source, destination }).ConfigureAwait(false));

    private Task<JsonElement?> CallAsync(string method, object args) =>
        host.Request("core.call", JsonSerializer.SerializeToElement(new { method, args }, AmmJson.Options));

    private static bool IsTrue(JsonElement? answer) => answer is { ValueKind: JsonValueKind.True };
}
