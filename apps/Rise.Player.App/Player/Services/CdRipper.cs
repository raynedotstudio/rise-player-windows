using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal enum CdRipFormat { Aac, Mp3, Wma, Flac, Alac }

internal sealed record CdRipOptions(CdRipFormat Format, int BitrateKbps)
{
    public bool IsLossless => Format is CdRipFormat.Flac or CdRipFormat.Alac;

    public string Extension => Format switch
    {
        CdRipFormat.Mp3 => ".mp3",
        CdRipFormat.Wma => ".wma",
        CdRipFormat.Flac => ".flac",
        _ => ".m4a",
    };

    public MpvConvertProfile Profile => Format switch
    {
        CdRipFormat.Aac => new MpvConvertProfile("ipod", "", "aac", false, false),
        CdRipFormat.Mp3 => new MpvConvertProfile("mp3", "", "libmp3lame", false, false),
        CdRipFormat.Wma => new MpvConvertProfile("asf", "", "wmav2", false, false),
        CdRipFormat.Flac => new MpvConvertProfile("flac", "", "flac", false, true),
        CdRipFormat.Alac => new MpvConvertProfile("ipod", "", "alac", false, true),
        _ => throw new ArgumentOutOfRangeException(nameof(Format), Format, null),
    };
}

public sealed record CdRipProgress(int TrackNumber, int TrackCount, string TrackTitle, double Percent);

// Rips audio CD tracks through libmpv's encoder (using the CD stream protocol) and tags the finished files.
internal static class CdRipper
{
    internal static readonly string[] FormatTags = { "AAC", "MP3", "WMA", "FLAC", "ALAC" };
    internal static readonly int[] Bitrates = { 96, 128, 192, 256, 320 };
    internal const string DefaultFormat = "AAC";
    internal const int DefaultBitrate = 256;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    internal static bool IsSupportedFormat(string? tag) =>
        FormatTags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    internal static string NormaliseFormat(string? tag) =>
        FormatTags.FirstOrDefault(format => string.Equals(format, tag, StringComparison.OrdinalIgnoreCase)) ?? DefaultFormat;

    internal static int NormaliseBitrate(int bitrate) => Bitrates.Contains(bitrate) ? bitrate : DefaultBitrate;

    internal static CdRipFormat ParseFormat(string? tag) => NormaliseFormat(tag) switch
    {
        "MP3" => CdRipFormat.Mp3,
        "WMA" => CdRipFormat.Wma,
        "FLAC" => CdRipFormat.Flac,
        "ALAC" => CdRipFormat.Alac,
        _ => CdRipFormat.Aac,
    };

    internal static Task RipAsync(AudioCdDisc disc, string destinationFolder, CdRipOptions options,
        Action<CdRipProgress>? onProgress = null, CancellationToken cancellationToken = default)
    {
        if (disc.Tracks.Count == 0) throw new InvalidOperationException(Strings.Get("Cd_NoAudioTracks.Text"));
        if (string.IsNullOrWhiteSpace(destinationFolder))
            throw new ArgumentException("Choose a folder to rip the CD to.", nameof(destinationFolder));
        Directory.CreateDirectory(destinationFolder);
        return RipTracksAsync(disc, destinationFolder, options, onProgress, cancellationToken);
    }

    private static async Task RipTracksAsync(AudioCdDisc disc, string destinationFolder, CdRipOptions options,
        Action<CdRipProgress>? onProgress, CancellationToken cancellationToken)
    {
        var converter = new MpvMediaConverter();
        var total = disc.Tracks.Count;
        for (var index = 0; index < total; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var track = disc.Tracks[index];
            var outputPath = Path.Combine(destinationFolder, BuildFileName(track, options.Extension));
            var trackStart = index * 100.0 / total;
            var trackSpan = 100.0 / total;
            onProgress?.Invoke(new CdRipProgress(track.Number, total, track.Title, trackStart));
            var request = new MpvConvertRequest(track.Path, outputPath, options.Profile, 0, false,
                options.IsLossless ? 0 : options.BitrateKbps);
            try
            {
                await converter.ConvertAsync(request, new InlineProgress<double>(percent =>
                    onProgress?.Invoke(new CdRipProgress(track.Number, total, track.Title,
                        trackStart + trackSpan * Math.Clamp(percent, 0, 100) / 100))), cancellationToken).ConfigureAwait(false);
                WriteTags(outputPath, disc, track);
            }
            catch
            {
                TryDelete(outputPath);
                throw;
            }
        }
        onProgress?.Invoke(new CdRipProgress(disc.Tracks[^1].Number, total, disc.Tracks[^1].Title, 100));
    }

    private static string BuildFileName(AudioCdTrack track, string extension)
    {
        var title = string.IsNullOrWhiteSpace(track.Title) ? $"Track {track.Number}" : track.Title;
        var sanitized = new string(title.Select(character =>
            Array.IndexOf(InvalidFileNameChars, character) >= 0 ? '_' : character).ToArray()).Trim().TrimEnd('.');
        if (sanitized.Length > 100) sanitized = sanitized[..100].TrimEnd();
        if (sanitized.Length == 0) sanitized = $"Track {track.Number}";
        return $"{track.Number:00} - {sanitized}{extension}";
    }

    private static void WriteTags(string path, AudioCdDisc disc, AudioCdTrack track)
    {
        try
        {
            var edit = new Rise.Library.Native.TagEdit
            {
                Title = track.Title,
                Artist = track.Artist,
                Album = disc.Title,
                AlbumArtist = disc.Artist,
                Genre = disc.Genre,
                TrackNumber = (uint)Math.Max(0, track.Number),
                TrackCount = (uint)disc.Tracks.Count,
                Year = disc.Year,
            };
            Rise.Library.Native.RiseMedia.WriteTags(path, edit, disc.Artwork);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to tag ripped track '{path}': {ex.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
