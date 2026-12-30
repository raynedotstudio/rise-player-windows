using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>
/// Puts the metadata of a file, which <paramref name="core"/> reads and writes, beside what the player and the file system
/// know of it.
/// </summary>
public sealed class MediaTagService(TagCore core)
{
    /// <summary>The rules themselves.</summary>
    public TagCore Core => core;

    public async Task<MediaTagData> ReadAsync(MediaTagInput input, string? defaultAppName = null)
    {
        var shown = await core.ShownAsync(input).ConfigureAwait(false);
        var tags = shown.Details;
        var kind = input.IsStream ? ResourceStrings.Get("Common_Network_Stream") : shown.Kind;
        var video = input.IsVideo
            ? new VideoTags(
                tags.Description, tags.Directors, tags.Producers, tags.Writers, tags.Publisher, tags.EncodedBy,
                tags.AgeRating, tags.Keywords, tags.Show, NumberText(tags.Season), NumberText(tags.Episode), tags.Network)
            : null;
        return new MediaTagData(
            input.PathOrEmpty, shown.IsLocal, input.IsVideo, shown.HoldsLyrics,
            tags.Title, tags.Artist, tags.Album, NumberText(tags.Track), tags.Genres, NumberText(tags.Year), tags.AlbumArtist, NumberText(tags.Disc),
            tags.Kbps, tags.Rating ?? -1, tags.Artwork ?? input.AlbumArt, tags.Lyrics,
            tags.Subtitle, tags.Composers, tags.Conductor, tags.Grouping, NumberText(tags.BeatsPerMinute), NumberText(tags.TrackCount),
            NumberText(tags.DiscCount), tags.Copyright, tags.Comment,
            shown.FileName,
            kind.Length > 0 ? kind : ResourceStrings.Get("Common_Unknown_Value"),
            string.IsNullOrWhiteSpace(defaultAppName) ? "Rise Media Player" : defaultAppName,
            shown.Folder,
            shown.Bytes is { } bytes ? FormatFileSize(bytes) : input.SizeTextOrEmpty,
            DateOf(shown.CreatedMs), DateOf(shown.ModifiedMs),
            tags is { Width: > 0, Height: > 0 } ? $"{tags.Width} × {tags.Height}" : "—",
            tags.DurationMs > 0 ? MediaText.Time(tags.DurationMs) : "—",
            shown.Bytes ?? input.Size, video);
    }

    private static DateTimeOffset DateOf(long? unixMs) =>
        unixMs is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime() : DateTimeOffset.Now;

    internal static string NumberText(uint number) => number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Writes what the user entered. Throws when the file cannot be written.</summary>
    public async Task SaveAsync(MediaTagUpdate update)
    {
        if (!await core.SaveAsync(update).ConfigureAwait(false)) throw new IOException(ResourceStrings.Get("Errors_Unable_To_Save_Tags"));
    }

    /// <summary>Null when they cannot be read. The window is still useful then.</summary>
    public async Task<EmbeddedSubtitles?> ReadSubtitlesAsync(string path)
    {
        try
        {
            return await core.ReadSubtitlesAsync(path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Subtitles of '{path}' could not be read: {ex.Message}");
            return null;
        }
    }

    public Task<SubtitleFile?> CheckSubtitlesAsync(string path) => core.CheckSubtitlesAsync(path);

    public Task<IReadOnlyList<string>> ReadLanguagesAsync() => core.ReadLanguagesAsync();

    public Task<AlbumTags> ReadAlbumAsync(IReadOnlyList<string> paths) => core.ReadAlbumAsync(paths);

    /// <summary>Writes what the user changed. Throws when some of the songs cannot be written; the others are.</summary>
    public async Task SaveAlbumAsync(AlbumUpdate update)
    {
        var failures = await core.WriteAlbumAsync(update).ConfigureAwait(false);
        if (failures.Count == 0) return;
        throw new IOException(ResourceStrings.Format("Album_Some_Not_Saved", failures.Count, update.Paths.Count, Path.GetFileName(failures[0].Path)));
    }

    /// <summary>Copies the metadata of a file to its conversion. Failing to is not an error, as the conversion itself succeeded.</summary>
    public async Task CopyMetadataAsync(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath) || !File.Exists(destinationPath)) return;
        try
        {
            await core.CopyAsync(sourcePath, destinationPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The conversion may still be open in another program, or have no room for them.
            Debug.WriteLine($"Tags could not be copied to '{destinationPath}': {ex.Message}");
        }
    }

    internal static string FormatFileSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }
        return $"{value:0.##} {units[unitIndex]} ({bytes:N0} bytes)";
    }
}
