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
    private static readonly HashSet<string> LyricCapableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".spx",
        ".m4a", ".aac", ".wma", ".wav", ".aif", ".aiff",
        ".ape", ".wv", ".mpc", ".tak"
    };

    public async Task<MediaTagData> ReadAsync(MediaTagInput input, string? defaultAppName = null)
    {
        var path = input.PathOrEmpty;
        var isLocal = !input.IsStream && !IsDiscUri(path) && File.Exists(path);
        var title = input.TitleOrEmpty;
        var artist = input.ArtistOrEmpty;
        var album = input.AlbumOrEmpty;
        var track = "";
        var genres = "";
        var year = "";
        var albumArtist = "";
        var disc = "";
        var bitrate = 0;
        var rating = -1d;
        var artwork = input.AlbumArt;
        var lyrics = input.FallbackLyricsOrEmpty;
        var subtitle = "";
        var composers = "";
        var conductor = "";
        var grouping = "";
        var bpm = "";
        var trackCount = "";
        var discCount = "";
        var copyright = "";
        var comment = "";
        var filename = input.IsStream ? path : Path.GetFileName(path);
        var ext = input.IsStream ? ResourceStrings.Get("Common_Network_Stream") : Path.GetExtension(path).ToUpperInvariant().TrimStart('.');
        if (string.IsNullOrWhiteSpace(ext)) ext = ResourceStrings.Get("Common_Unknown_Value");
        var opensWith = string.IsNullOrWhiteSpace(defaultAppName) ? "Rise Media Player" : defaultAppName;
        var location = input.IsStream ? path : (Path.GetDirectoryName(path) ?? path);
        var size = input.SizeTextOrEmpty;
        var sizeInBytes = input.Size;
        VideoTags? video = null;
        var createdDate = DateTimeOffset.Now;
        var modifiedDate = DateTimeOffset.Now;
        var resolution = "—";
        var durationText = "—";
        var supportsLyrics = !input.IsVideo && isLocal && LyricCapableExtensions.Contains(Path.GetExtension(path));

        if (isLocal)
        {
            try
            {
                var info = new FileInfo(path);
                size = FormatFileSize(info.Length);
                sizeInBytes = info.Length;
                createdDate = new DateTimeOffset(info.CreationTime);
                modifiedDate = new DateTimeOffset(info.LastWriteTime);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The file went away or is protected. The size and dates sent by the player are shown instead.
                Debug.WriteLine($"File details for '{path}' could not be read: {ex.Message}");
            }

            TagDetails? details = null;
            try
            {
                details = await core.ReadAsync(path).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Another program may have the file open. The player's own details are still shown.
                Debug.WriteLine($"Tags of '{path}' could not be read: {ex.Message}");
            }

            if (details != null)
            {
                if (!string.IsNullOrWhiteSpace(details.Title)) title = details.Title;
                if (!string.IsNullOrWhiteSpace(details.Artist)) artist = details.Artist;
                if (!string.IsNullOrWhiteSpace(details.Album)) album = details.Album;
                if (!string.IsNullOrWhiteSpace(details.Lyrics)) lyrics = details.Lyrics;
                track = NumberText(details.Track);
                genres = details.Genres;
                year = NumberText(details.Year);
                albumArtist = details.AlbumArtist;
                disc = NumberText(details.Disc);
                bitrate = details.Kbps;
                rating = details.Rating ?? -1;
                subtitle = details.Subtitle;
                composers = details.Composers;
                conductor = details.Conductor;
                grouping = details.Grouping;
                bpm = NumberText(details.BeatsPerMinute);
                trackCount = NumberText(details.TrackCount);
                discCount = NumberText(details.DiscCount);
                copyright = details.Copyright;
                comment = details.Comment;
                if (details.DurationMs > 0) durationText = FormatDuration(TimeSpan.FromMilliseconds(details.DurationMs));
                if (details.Width > 0 && details.Height > 0) resolution = $"{details.Width} × {details.Height}";
                if (input.IsVideo)
                {
                    video = new VideoTags(
                        details.Description, details.Directors, details.Producers, details.Writers, details.Publisher, details.EncodedBy,
                        details.AgeRating, details.Keywords, details.Show, NumberText(details.Season), NumberText(details.Episode), details.Network);
                }
                if (artwork is not { Length: > 0 }) artwork = details.Artwork ?? artwork;
            }
        }

        return new MediaTagData(
            path, isLocal, input.IsVideo, supportsLyrics,
            title, artist, album, track, genres, year, albumArtist, disc,
            bitrate, rating, artwork, lyrics,
            subtitle, composers, conductor, grouping, bpm, trackCount, discCount, copyright, comment,
            filename, ext, opensWith, location, size, createdDate, modifiedDate,
            resolution, durationText, sizeInBytes, video ?? (input.IsVideo ? new VideoTags() : null));
    }

    private static string NumberText(uint number) => number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Writes what the user entered. Throws when the file cannot be written.</summary>
    public async Task SaveAsync(MediaTagUpdate update)
    {
        if (!await core.WriteAsync(update).ConfigureAwait(false)) throw new IOException(ResourceStrings.Get("Errors_Unable_To_Save_Tags"));
        // Last, so that trying again after a failure does not put them in twice.
        if (update.Subtitles is { } subtitles) await core.EditSubtitlesAsync(update.Path, subtitles).ConfigureAwait(false);
        if (!update.DatesChanged) return;
        if (update.CreatedDate.HasValue) File.SetCreationTime(update.Path, update.CreatedDate.Value.LocalDateTime);
        if (update.ModifiedDate.HasValue) File.SetLastWriteTime(update.Path, update.ModifiedDate.Value.LocalDateTime);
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

    private static bool IsDiscUri(string path) =>
        path.StartsWith("cdda://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("dvd://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("dvdnav://", StringComparison.OrdinalIgnoreCase);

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

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss");
}
