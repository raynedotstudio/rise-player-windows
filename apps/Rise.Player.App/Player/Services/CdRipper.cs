using System;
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
    internal static Task RipAsync(AudioCdDisc disc, string destinationFolder, string format, int bitrate,
        Action<CdRipProgress> onProgress, CancellationToken cancellationToken = default)
    {
        if (disc.Tracks.Count == 0) throw new InvalidOperationException(Strings.Get("Cd_NoAudioTracks.Text"));
        var rip = new RiseRip(destinationFolder, format, Math.Max(0, bitrate), disc.Title, disc.Artist, disc.Genre, disc.Year,
            [.. disc.Tracks.Select(track => new RiseRipTrack(track.Number, track.Title, track.Artist, track.Path))]);
        return Task.Run(() => RiseConverter.Rip(MpvNative.RuntimePath, rip, disc.Artwork, (at, percent) =>
            onProgress(new CdRipProgress(disc.Tracks[at].Number, disc.Tracks.Count, disc.Tracks[at].Title, percent)), cancellationToken), cancellationToken);
    }
}
