using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Reads an audio CD's table of contents and CD-TEXT locally, then enriches it with MusicBrainz and cover art.
internal static class AudioCdService
{
    private sealed record LocalTrack(int Number, TimeSpan Duration, string Path);

    private sealed record LocalDisc(string Device, string DiscId, CdTextInfo Text, IReadOnlyList<LocalTrack> Tracks);

    private sealed record OnlineDetails(CdLookupRelease Release, byte[]? Artwork);

    internal static async Task<AudioCdDisc> LoadAsync(string driveName, bool enrichOnline = true, CancellationToken cancellationToken = default)
    {
        var device = DiscHelper.NormalizeDriveName(driveName);
        if (device.Length == 0) throw new InvalidOperationException("Invalid optical drive name.");

        var local = await Task.Run(() => ReadLocal(device), cancellationToken);
        if (local.Tracks.Count == 0) throw new InvalidOperationException(Strings.Get("Cd_NoAudioTracks.Text"));
        OnlineDetails? lookup = null;
        if (enrichOnline && local.DiscId.Length > 0)
            lookup = await LookUpAsync(local.DiscId, local.Tracks.Count, cancellationToken);

        var release = lookup?.Release;
        var unknownArtist = Strings.Get("Cd_UnknownArtist.Text");
        var names = CdDiscNames.For(local.Tracks.Select(track => track.Number), local.Text, release, new CdDiscNames(
            Strings.Get("ContentHub_AudioCd.Content"), unknownArtist,
            [.. local.Tracks.Select(track => new CdLookupTrack(Strings.Format("Cd_TrackTitle.Text", track.Number), unknownArtist))]));
        var tracks = local.Tracks.Zip(names.Tracks, (track, name) =>
            new AudioCdTrack(track.Number, name.Title, name.Artist, track.Duration, track.Path)).ToArray();
        return new AudioCdDisc(device, local.DiscId, names.Title, names.Artist, release?.Genre ?? "", release?.Year ?? 0,
            tracks, lookup?.Artwork);
    }

    private static LocalDisc ReadLocal(string device)
    {
        using var drive = CdDrive.Open(device);
        var toc = drive.ReadToc();
        var packs = drive.ReadCdText();
        var text = packs is null ? CdTextInfo.Empty : CdTextParser.Parse(packs);

        var audioTracks = toc.Tracks.Where(track => track.IsAudio && track.SectorCount > 0)
            .OrderBy(track => track.Number)
            .ToArray();
        var tracks = new List<LocalTrack>(audioTracks.Length);
        foreach (var track in audioTracks)
        {
            var path = DiscHelper.BuildAudioCdTrackUri(device, track.Number);
            tracks.Add(new LocalTrack(track.Number, track.Duration, path));
        }
        return new LocalDisc(device, CdDiscId.Compute(toc), text, tracks);
    }

    // Null when the disc is not known, or the answer takes longer than a listener should wait for names.
    private static async Task<OnlineDetails?> LookUpAsync(string discId, int trackCount, CancellationToken cancellationToken)
    {
        if (await StreamingShell.Client.DiscReleaseAsync(discId, trackCount, cancellationToken).ConfigureAwait(false) is not { } release) return null;
        var hasCover = release is { HasFrontArt: true, ReleaseId.Length: > 0 };
        return new OnlineDetails(release, hasCover ? await StreamingShell.Client.DiscCoverAsync(release.ReleaseId, cancellationToken).ConfigureAwait(false) : null);
    }
}
