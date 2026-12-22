using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Amm;

public static class MediaTagService
{
    private static readonly HashSet<string> LyricCapableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".spx",
        ".m4a", ".aac", ".wma", ".wav", ".aif", ".aiff",
        ".ape", ".wv", ".mpc", ".tak"
    };

    public static MediaTagData Read(MediaTagInput input, string? defaultAppName = null)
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

            try
            {
                using var file = TagLib.File.Create(path);
                if (!string.IsNullOrWhiteSpace(file.Tag.Title)) title = file.Tag.Title;
                if (!string.IsNullOrWhiteSpace(file.Tag.JoinedPerformers)) artist = file.Tag.JoinedPerformers;
                if (!string.IsNullOrWhiteSpace(file.Tag.Album)) album = file.Tag.Album;
                if (file.Tag.Track > 0) track = file.Tag.Track.ToString(CultureInfo.InvariantCulture);
                genres = file.Tag.JoinedGenres ?? "";
                if (file.Tag.Year > 0) year = file.Tag.Year.ToString(CultureInfo.InvariantCulture);
                albumArtist = file.Tag.JoinedAlbumArtists ?? "";
                if (file.Tag.Disc > 0) disc = file.Tag.Disc.ToString(CultureInfo.InvariantCulture);
                bitrate = file.Properties.AudioBitrate;
                rating = ReadRating(file);

                subtitle = file.Tag.Subtitle ?? "";
                composers = file.Tag.JoinedComposers ?? "";
                conductor = file.Tag.Conductor ?? "";
                grouping = file.Tag.Grouping ?? "";
                if (file.Tag.BeatsPerMinute > 0) bpm = file.Tag.BeatsPerMinute.ToString(CultureInfo.InvariantCulture);
                if (file.Tag.TrackCount > 0) trackCount = file.Tag.TrackCount.ToString(CultureInfo.InvariantCulture);
                if (file.Tag.DiscCount > 0) discCount = file.Tag.DiscCount.ToString(CultureInfo.InvariantCulture);
                copyright = file.Tag.Copyright ?? "";
                comment = file.Tag.Comment ?? "";

                if (!string.IsNullOrWhiteSpace(file.Tag.Lyrics))
                    lyrics = file.Tag.Lyrics;

                if (file.Properties.Duration > TimeSpan.Zero)
                    durationText = FormatDuration(file.Properties.Duration);

                if (file.Properties.VideoWidth > 0 && file.Properties.VideoHeight > 0)
                    resolution = $"{file.Properties.VideoWidth} × {file.Properties.VideoHeight}";

                if ((artwork == null || artwork.Length == 0) && !input.IsVideo)
                {
                    var pic = file.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover)
                        ?? file.Tag.Pictures.FirstOrDefault(p => p.Data.Count > 0);
                    if (pic != null) artwork = pic.Data.ToArray();
                }

                if (supportsLyrics)
                {
                    const TagLib.TagTypes supportedLyricTags = TagLib.TagTypes.Id3v2 | TagLib.TagTypes.Xiph |
                        TagLib.TagTypes.Apple | TagLib.TagTypes.Asf | TagLib.TagTypes.Ape;
                    if ((file.TagTypes & supportedLyricTags) == 0 && (file.TagTypesOnDisk & supportedLyricTags) == 0)
                    {
                        var extLower = Path.GetExtension(path).ToLowerInvariant();
                        supportsLyrics = extLower is ".mp3" or ".flac" or ".ogg" or ".oga" or ".opus" or ".m4a" or ".wma";
                    }
                }
            }
            catch (Exception ex)
            {
                // TagLib throws index, null and format errors on damaged files as well as its own types.
                // Whatever was read before the failure, and the player's own details, are still shown.
                Debug.WriteLine($"Tags of '{path}' could not be read: {ex.Message}");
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

    public static async Task SaveAsync(MediaTagUpdate update)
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

                if (update.DatesChanged)
                {
                    if (update.CreatedDate.HasValue)
                        File.SetCreationTime(update.Path, update.CreatedDate.Value.LocalDateTime);
                    if (update.ModifiedDate.HasValue)
                        File.SetLastWriteTime(update.Path, update.ModifiedDate.Value.LocalDateTime);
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

    public static void CopyMetadata(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath) || !File.Exists(destinationPath)) return;
        try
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
                WriteRating(dst, rating);

            dst.Save();
        }
        catch (Exception ex)
        {
            // The conversion itself succeeded, so a container that rejects these tags must not turn it into a failure.
            Debug.WriteLine($"Tags could not be copied to '{destinationPath}': {ex.Message}");
        }
    }

    private static uint ParseUint(string raw) =>
        uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double ReadRating(TagLib.File file)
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

        return -1;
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
