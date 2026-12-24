using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>
/// Reads and writes the metadata of files. Sound files go to <paramref name="core"/>; TagLib does the rest, which are
/// videos and what the core cannot read, such as WMA and Matroska.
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
                if (!input.IsVideo) details = await core.ReadAsync(path).ConfigureAwait(false);
                if (details == null)
                {
                    using var file = TagLib.File.Create(path);
                    details = ReadWithTagLib(file, input.IsVideo);
                    if (file.Properties.VideoWidth > 0 && file.Properties.VideoHeight > 0)
                        resolution = $"{file.Properties.VideoWidth} × {file.Properties.VideoHeight}";
                }
            }
            catch (Exception ex)
            {
                // Another program may have the file open, and TagLib throws index, null and format errors on damaged
                // files as well as its own types. The player's own details are still shown.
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
                if (artwork is not { Length: > 0 }) artwork = details.Artwork ?? artwork;
            }
        }

        if (resolution == "—" && input.IsVideo)
        {
            var videoTrack = input.TrackList.FirstOrDefault(t => t.Kind == "Video" && t.Width > 0 && t.Height > 0);
            if (videoTrack != null) resolution = $"{videoTrack.Width} × {videoTrack.Height}";
        }

        var audioTracks = input.TrackList.Where(t => t.Kind == "Audio").Select(t => t.Label).ToArray();
        var subTracks = input.TrackList.Where(t => t.Kind == "Subtitle").Select(t => t.Label).ToArray();
        var audioSummary = audioTracks.Length > 0 ? string.Join(", ", audioTracks) : ResourceStrings.Get("Common_None_Value");
        var subtitleSummary = subTracks.Length > 0 ? string.Join(", ", subTracks) : ResourceStrings.Get("Common_None_Value");

        return new MediaTagData(
            path, isLocal, input.IsVideo, supportsLyrics,
            title, artist, album, track, genres, year, albumArtist, disc,
            bitrate, rating, artwork, lyrics,
            subtitle, composers, conductor, grouping, bpm, trackCount, discCount, copyright, comment,
            filename, ext, opensWith, location, size, createdDate, modifiedDate,
            resolution, durationText, audioSummary, subtitleSummary);
    }

    private static TagDetails ReadWithTagLib(TagLib.File file, bool isVideo)
    {
        var tag = file.Tag;
        var cover = isVideo
            ? null
            : tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? tag.Pictures.FirstOrDefault(p => p.Data.Count > 0);
        return new TagDetails(
            tag.Title ?? "", tag.Subtitle ?? "", tag.JoinedPerformers ?? "", tag.Album ?? "", tag.JoinedAlbumArtists ?? "",
            tag.JoinedComposers ?? "", tag.Conductor ?? "", tag.JoinedGenres ?? "", tag.Grouping ?? "", tag.Copyright ?? "",
            tag.Comment ?? "", tag.Lyrics ?? "", tag.Year, tag.Track, tag.TrackCount, tag.Disc, tag.DiscCount, tag.BeatsPerMinute,
            ReadRating(file), cover?.Data.ToArray(), (long)file.Properties.Duration.TotalMilliseconds, file.Properties.AudioBitrate);
    }

    private static string NumberText(uint number) => number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Writes what the user entered. Throws when the file cannot be written.</summary>
    public async Task SaveAsync(MediaTagUpdate update)
    {
        if (update.IsVideo || !await core.WriteAsync(update).ConfigureAwait(false)) await SaveWithTagLibAsync(update).ConfigureAwait(false);
        if (!update.DatesChanged) return;
        if (update.CreatedDate.HasValue) File.SetCreationTime(update.Path, update.CreatedDate.Value.LocalDateTime);
        if (update.ModifiedDate.HasValue) File.SetLastWriteTime(update.Path, update.ModifiedDate.Value.LocalDateTime);
    }

    private static async Task SaveWithTagLibAsync(MediaTagUpdate update)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using (var file = TagLib.File.Create(update.Path))
                {
                    file.Tag.Title = update.Title;
                    file.Tag.Year = ParseUint(update.Year);
                    file.Tag.Subtitle = update.Subtitle;
                    file.Tag.Composers = SplitValues(update.Composers);
                    file.Tag.Genres = SplitValues(update.Genres);
                    file.Tag.Performers = SplitValues(update.Artist);
                    file.Tag.AlbumArtists = SplitValues(update.AlbumArtist);
                    file.Tag.Copyright = update.Copyright;
                    file.Tag.Comment = update.Comment;

                    if (!update.IsVideo)
                    {
                        file.Tag.Album = update.Album;
                        file.Tag.Track = ParseUint(update.Track);
                        file.Tag.TrackCount = ParseUint(update.TrackCount);
                        file.Tag.Disc = ParseUint(update.Disc);
                        file.Tag.DiscCount = ParseUint(update.DiscCount);
                        file.Tag.Conductor = update.Conductor;
                        file.Tag.Grouping = update.Grouping;
                        file.Tag.BeatsPerMinute = ParseUint(update.BeatsPerMinute);
                        WriteRating(file, update.Rating);

                        if (update.ArtworkChanged && update.Artwork != null)
                        {
                            file.Tag.Pictures = new TagLib.IPicture[]
                            {
                                new TagLib.Picture(new TagLib.ByteVector(update.Artwork))
                                {
                                    Type = TagLib.PictureType.FrontCover,
                                    MimeType = "image/png"
                                }
                            };
                        }

                        if (update.LyricsChanged)
                            file.Tag.Lyrics = update.Lyrics;
                    }

                    file.Save();
                }

                return;
            }
            catch (IOException ex)
            {
                lastError = ex;
                await Task.Delay(80).ConfigureAwait(false);
            }
        }
        throw lastError ?? new IOException(ResourceStrings.Get("Errors_Unable_To_Save_Tags"));
    }

    /// <summary>Copies the metadata of a file to its conversion. Failing to is not an error, as the conversion itself succeeded.</summary>
    public async Task CopyMetadataAsync(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath) || !File.Exists(destinationPath)) return;
        try
        {
            if (!await core.CopyAsync(sourcePath, destinationPath).ConfigureAwait(false)) CopyWithTagLib(sourcePath, destinationPath);
        }
        catch (Exception ex)
        {
            // Some containers reject these tags, in ways of their own.
            Debug.WriteLine($"Tags could not be copied to '{destinationPath}': {ex.Message}");
        }
    }

    private static void CopyWithTagLib(string sourcePath, string destinationPath)
    {
        using var src = TagLib.File.Create(sourcePath);
        using var dst = TagLib.File.Create(destinationPath);

        dst.Tag.Title = src.Tag.Title;
        dst.Tag.Subtitle = src.Tag.Subtitle;
        dst.Tag.Description = src.Tag.Description;
        dst.Tag.Comment = src.Tag.Comment;
        dst.Tag.Performers = src.Tag.Performers;
        dst.Tag.AlbumArtists = src.Tag.AlbumArtists;
        dst.Tag.Composers = src.Tag.Composers;
        dst.Tag.Conductor = src.Tag.Conductor;
        dst.Tag.Album = src.Tag.Album;
        dst.Tag.Genres = src.Tag.Genres;
        dst.Tag.Year = src.Tag.Year;
        dst.Tag.Track = src.Tag.Track;
        dst.Tag.TrackCount = src.Tag.TrackCount;
        dst.Tag.Disc = src.Tag.Disc;
        dst.Tag.DiscCount = src.Tag.DiscCount;
        dst.Tag.Grouping = src.Tag.Grouping;
        dst.Tag.Copyright = src.Tag.Copyright;
        dst.Tag.BeatsPerMinute = src.Tag.BeatsPerMinute;

        if (!string.IsNullOrEmpty(src.Tag.Lyrics))
            dst.Tag.Lyrics = src.Tag.Lyrics;

        if (src.Tag.Pictures is { Length: > 0 })
            dst.Tag.Pictures = src.Tag.Pictures;

        var rating = ReadRating(src);
        if (rating >= 0.5)
            WriteRating(dst, rating.Value);

        dst.Save();
    }

    private static uint ParseUint(string raw) =>
        uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double? ReadRating(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Id3v2, create: false) is TagLib.Id3v2.Tag id3)
        {
            var popm = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().FirstOrDefault();
            if (popm != null && popm.Rating > 0)
            {
                return popm.Rating switch
                {
                    < 32 => 1,
                    < 96 => 2,
                    < 160 => 3,
                    < 224 => 4,
                    _ => 5
                };
            }
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, create: false) is TagLib.Ogg.XiphComment xiph)
        {
            var raw = xiph.GetField("RATING").FirstOrDefault();
            if (ParsePercentRating(raw) is { } stars) return stars;
        }

        if (file.GetTag(TagLib.TagTypes.Apple, create: false) is TagLib.Mpeg4.AppleTag apple)
        {
            var raw = apple.GetDashBox("com.apple.iTunes", "RATING");
            if (ParsePercentRating(raw) is { } stars) return stars;
        }

        if (file.GetTag(TagLib.TagTypes.Asf, create: false) is TagLib.Asf.Tag asf)
        {
            var raw = asf.GetDescriptorString("WM/SharedUserRating");
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && val > 0)
                return val > 5 ? Math.Clamp(Math.Round(val / 25.0) + 1, 1, 5) : Math.Clamp(val, 1, 5);
        }

        return null;
    }

    // "RATING" holds either stars (up to 5) or a percentage.
    private static double? ParsePercentRating(string? raw)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0) return null;
        return Math.Clamp(value > 5 ? Math.Round(value / 20.0) : value, 1, 5);
    }

    private static void WriteRating(TagLib.File file, double rating)
    {
        var stars = rating >= 0.5 ? (int)Math.Clamp(Math.Round(rating), 1, 5) : 0;
        byte popmByte = stars switch
        {
            5 => 255,
            4 => 196,
            3 => 128,
            2 => 64,
            1 => 1,
            _ => 0
        };

        var ext = Path.GetExtension(file.Name).ToLowerInvariant();
        var allowCreateId3 = ext is ".mp3" or ".wav" or ".aiff" or ".aif";
        if (file.GetTag(TagLib.TagTypes.Id3v2, create: allowCreateId3) is TagLib.Id3v2.Tag id3)
        {
            var popm = TagLib.Id3v2.PopularimeterFrame.Get(id3, "Windows Media Player 9 Series", create: popmByte > 0);
            if (popm != null) popm.Rating = popmByte;
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, create: false) is TagLib.Ogg.XiphComment xiph)
        {
            if (stars > 0)
                xiph.SetField("RATING", (stars * 20).ToString(CultureInfo.InvariantCulture));
            else
                xiph.RemoveField("RATING");
        }

        if (file.GetTag(TagLib.TagTypes.Apple, create: false) is TagLib.Mpeg4.AppleTag apple)
        {
            apple.SetDashBox("com.apple.iTunes", "RATING",
                stars > 0 ? (stars * 20).ToString(CultureInfo.InvariantCulture) : "");
        }

        if (file.GetTag(TagLib.TagTypes.Asf, create: false) is TagLib.Asf.Tag asf)
        {
            var wmpRating = stars switch { 5 => "99", 4 => "75", 3 => "50", 2 => "25", 1 => "1", _ => "" };
            asf.SetDescriptorString(wmpRating, "WM/SharedUserRating");
        }
    }

    private static bool IsDiscUri(string path) =>
        path.StartsWith("cdda://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("dvd://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("dvdnav://", StringComparison.OrdinalIgnoreCase);

    private static string[] SplitValues(string raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string FormatFileSize(long bytes)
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
