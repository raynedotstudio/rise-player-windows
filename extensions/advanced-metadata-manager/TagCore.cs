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
    int Kbps,
    int Width,
    int Height);

/// <summary>
/// The editing of tags the player shares with its macOS and Linux versions (<c>native/rise-core/src/media/details</c>).
/// It knows the usual sound and video files, and only touches what an edit changes.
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
        // What is null stays as it is. The window does not show these for a video.
        edit = new
        {
            update.Title,
            update.Subtitle,
            update.Artist,
            Album = update.IsVideo ? null : update.Album,
            update.AlbumArtist,
            update.Composers,
            Conductor = update.IsVideo ? null : update.Conductor,
            update.Genres,
            Grouping = update.IsVideo ? null : update.Grouping,
            update.Copyright,
            update.Comment,
            Lyrics = update.LyricsChanged && !update.IsVideo ? update.Lyrics ?? "" : null,
            update.Year,
            Track = update.IsVideo ? null : update.Track,
            TrackCount = update.IsVideo ? null : update.TrackCount,
            Disc = update.IsVideo ? null : update.Disc,
            DiscCount = update.IsVideo ? null : update.DiscCount,
            BeatsPerMinute = update.IsVideo ? null : update.BeatsPerMinute,
            Rating = update.IsVideo ? null : (double?)update.Rating,
            Artwork = update.ArtworkChanged && !update.IsVideo ? update.Artwork : null,
        },
    }).ConfigureAwait(false));

    /// <summary>False, with the destination as it was, when the core cannot do this with either file.</summary>
    public async Task<bool> CopyAsync(string source, string destination) =>
        IsTrue(await CallAsync("tags.copy", new { source, destination }).ConfigureAwait(false));

    private Task<JsonElement?> CallAsync(string method, object args) =>
        host.Request("core.call", JsonSerializer.SerializeToElement(new { method, args }, AmmJson.Options));

    private static bool IsTrue(JsonElement? answer) => answer is { ValueKind: JsonValueKind.True };
}
