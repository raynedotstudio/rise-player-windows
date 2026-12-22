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
    private const int MetadataTimeoutMs = 2500;
    private const int MaxLookupChars = 4_000_000;
    private const int MaxArtworkBytes = 8 * 1024 * 1024;
    private static readonly SessionLookupCache<MusicBrainzLookup> Lookups = new();

    private sealed record LocalTrack(int Number, TimeSpan Duration, string Path);

    private sealed record LocalDisc(string Device, string DiscId, CdTextInfo Text, IReadOnlyList<LocalTrack> Tracks);

    private sealed record MusicBrainzLookup(CdLookupRelease Release, byte[]? Artwork);

    internal static async Task<AudioCdDisc> LoadAsync(string driveName, bool enrichOnline = true, CancellationToken cancellationToken = default)
    {
        var device = DiscHelper.NormalizeDriveName(driveName);
        if (device.Length == 0) throw new InvalidOperationException("Invalid optical drive name.");

        var local = await Task.Run(() => ReadLocal(device), cancellationToken);
        if (local.Tracks.Count == 0) throw new InvalidOperationException(Strings.Get("Cd_NoAudioTracks.Text"));
        MusicBrainzLookup? lookup = null;
        if (enrichOnline && local.DiscId.Length > 0 && NetworkStatus.HasInternetAccess())
            lookup = await GetLookupAsync(local.DiscId, local.Tracks.Count, cancellationToken);

        var release = lookup?.Release;
        var albumTitle = FirstNonEmpty(local.Text.Title, release?.Title, Strings.Get("ContentHub_AudioCd.Content"));
        var albumArtist = FirstNonEmpty(local.Text.Artist, release?.Artist, Strings.Get("Cd_UnknownArtist.Text"));
        var lookupTracks = release is not null && release.Tracks.Count == local.Tracks.Count ? release.Tracks : null;

        var tracks = new List<AudioCdTrack>(local.Tracks.Count);
        for (var i = 0; i < local.Tracks.Count; i++)
        {
            var source = local.Tracks[i];
            var textTrack = local.Text.Tracks.TryGetValue(source.Number, out var found) ? found : null;
            var remoteTrack = lookupTracks?[i];
            var title = FirstNonEmpty(textTrack?.Title, remoteTrack?.Title, Strings.Format("Cd_TrackTitle.Text", source.Number));
            var artist = FirstNonEmpty(textTrack?.Artist, remoteTrack?.Artist, albumArtist);
            tracks.Add(new AudioCdTrack(source.Number, title, artist, source.Duration, source.Path));
        }

        return new AudioCdDisc(device, local.DiscId, albumTitle, albumArtist, release?.Genre ?? "", release?.Year ?? 0,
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

    private static async Task<MusicBrainzLookup?> GetLookupAsync(string discId, int trackCount, CancellationToken cancellationToken)
    {
        try
        {
            return await Lookups.GetOrAddAsync(discId, () => FetchLookupAsync(discId, trackCount), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return null; }
    }

    private static async Task<MusicBrainzLookup?> FetchLookupAsync(string discId, int expectedTracks)
    {
        using var timeout = new CancellationTokenSource(MetadataTimeoutMs);
        try
        {
            var url = $"https://musicbrainz.org/ws/2/discid/{Uri.EscapeDataString(discId)}?fmt=json&inc=recordings+artists+release-groups+genres";
            var json = await StreamingHttp.GetStringAsync(new Uri(url), MaxLookupChars, timeout.Token).ConfigureAwait(false);
            var release = CdMetadataParser.ParseMusicBrainzDiscId(json, discId, expectedTracks);
            if (release is null) return null;

            byte[]? artwork = null;
            if (release.HasFrontArt && release.ReleaseId.Length > 0)
            {
                try
                {
                    artwork = await StreamingHttp.GetBytesAsync(
                        $"https://coverartarchive.org/release/{Uri.EscapeDataString(release.ReleaseId)}/front-500",
                        MaxArtworkBytes, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
            return new MusicBrainzLookup(release, artwork);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
}
