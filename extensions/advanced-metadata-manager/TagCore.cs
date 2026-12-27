using System;
using System.Collections.Generic;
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
    int Height,
    string Description = "",
    string Directors = "",
    string Producers = "",
    string Writers = "",
    string Publisher = "",
    string EncodedBy = "",
    string AgeRating = "",
    string Keywords = "",
    string Show = "",
    string Network = "",
    uint Season = 0,
    uint Episode = 0);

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
            AlbumArtist = update.IsVideo ? null : update.AlbumArtist,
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
            update.Rating,
            // No bytes take the picture away.
            Artwork = update.ArtworkChanged ? update.Artwork ?? [] : null,
            update.Video?.Description,
            update.Video?.Directors,
            update.Video?.Producers,
            update.Video?.Writers,
            update.Video?.Publisher,
            update.Video?.EncodedBy,
            update.Video?.AgeRating,
            update.Video?.Keywords,
            update.Video?.Show,
            update.Video?.Season,
            update.Video?.Episode,
            update.Video?.Network,
        },
    }).ConfigureAwait(false));

    public async Task<AlbumTags> ReadAlbumAsync(IReadOnlyList<string> paths) =>
        (await CallAsync("tags.readAlbum", new { paths }).ConfigureAwait(false))?.Deserialize<AlbumTags>(AmmJson.Options)
        ?? throw new InvalidOperationException("The player did not read the album.");

    /// <summary>Answers with the songs that could not be written.</summary>
    public async Task<IReadOnlyList<AlbumFailure>> WriteAlbumAsync(AlbumUpdate update) =>
        (await CallAsync("tags.writeAlbum", new { update.Paths, update.Edit, update.Songs, update.Values }).ConfigureAwait(false))?.Deserialize<AlbumFailure[]>(AmmJson.Options) ?? [];

    /// <summary>Null when the core does not know this kind of file.</summary>
    public async Task<EmbeddedSubtitles?> ReadSubtitlesAsync(string path) =>
        (await CallAsync("tracks.subtitles", new { path }).ConfigureAwait(false))?.Deserialize<EmbeddedSubtitles>(AmmJson.Options);

    /// <summary>Null when there are none in the file.</summary>
    public async Task<SubtitleFile?> CheckSubtitlesAsync(string path) =>
        (await CallAsync("tracks.checkSubtitles", new { path }).ConfigureAwait(false))?.Deserialize<SubtitleFile>(AmmJson.Options);

    public Task EditSubtitlesAsync(string path, SubtitleEdit edit) => CallAsync("tracks.editSubtitles", new { path, edit.Remove, edit.Add });

    /// <summary>The codes of the languages that subtitles can have.</summary>
    public async Task<IReadOnlyList<string>> ReadLanguagesAsync() =>
        (await CallAsync("tracks.languages", new { }).ConfigureAwait(false))?.Deserialize<string[]>(AmmJson.Options) ?? [];

    /// <summary>False, with the destination as it was, when the core cannot do this with either file.</summary>
    public async Task<bool> CopyAsync(string source, string destination) =>
        IsTrue(await CallAsync("tags.copy", new { source, destination }).ConfigureAwait(false));

    private Task<JsonElement?> CallAsync(string method, object args) =>
        host.Request("core.call", JsonSerializer.SerializeToElement(new { method, args }, AmmJson.Options));

    private static bool IsTrue(JsonElement? answer) => answer is { ValueKind: JsonValueKind.True };
}
