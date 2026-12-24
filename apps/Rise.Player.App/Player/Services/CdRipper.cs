using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

public sealed record CdRipProgress(int TrackNumber, int TrackCount, string TrackTitle, double Percent);

// Copies an audio CD's tracks to files and tags them.
internal static class CdRipper
{
    internal static async Task RipAsync(AudioCdDisc disc, string destinationFolder, string format, int bitrate,
        Action<CdRipProgress>? onProgress = null, CancellationToken cancellationToken = default)
    {
        if (disc.Tracks.Count == 0) throw new InvalidOperationException(Strings.Get("Cd_NoAudioTracks.Text"));
        if (string.IsNullOrWhiteSpace(destinationFolder))
            throw new ArgumentException("Choose a folder to rip the CD to.", nameof(destinationFolder));
        Directory.CreateDirectory(destinationFolder);

        var plan = CdRipPlan.For(disc.Tracks.Select(track => (track.Number, track.Title)), format, bitrate);
        var total = disc.Tracks.Count;
        for (var index = 0; index < total; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var track = disc.Tracks[index];
            var outputPath = Path.Combine(destinationFolder, plan.Files[index]);
            var done = index;
            void Report(double percent) => onProgress?.Invoke(new CdRipProgress(track.Number, total, track.Title,
                (done * 100 + Math.Clamp(percent, 0, 100)) / total));
            Report(0);
            var conversion = new RiseConversion(track.Path, outputPath, plan.Container, plan.AudioCodec, IsLossless: plan.IsLossless, Kbps: plan.Kbps);
            await MediaConverter.ConvertAsync(conversion, Report, cancellationToken).ConfigureAwait(false);
            WriteTags(outputPath, disc, track);
        }
        onProgress?.Invoke(new CdRipProgress(disc.Tracks[^1].Number, total, disc.Tracks[^1].Title, 100));
    }

    private static void WriteTags(string path, AudioCdDisc disc, AudioCdTrack track)
    {
        try
        {
            var edit = new TagEdit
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
            RiseMedia.WriteTags(path, edit, disc.Artwork);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to tag ripped track '{path}': {ex.Message}");
        }
    }
}
