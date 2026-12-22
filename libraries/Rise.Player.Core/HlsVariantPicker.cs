using System.Globalization;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>Chooses which stream of an HLS master playlist to play as motion artwork.</summary>
public static partial class HlsVariantPicker
{
    // Motion artwork is shown at a few hundred pixels, or faded behind a page title. A decoder holds several whole
    // frames, so a stream larger than this only costs memory, battery and start-up time.
    private const long EnoughPixels = 640 * 640;

    /// <summary>
    /// The smallest stream that is large enough for artwork, or the largest one when none is. H.264 comes before HEVC,
    /// which needs an optional codec on Windows. Null when the text holds no streams.
    /// </summary>
    public static Uri? PickForArtwork(string masterPlaylist, Uri baseUri)
    {
        (Uri Uri, bool IsH264, long Pixels, long Bandwidth)? best = null;
        string? info = null;
        foreach (var raw in masterPlaylist.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
            {
                info = line;
                continue;
            }
            if (info is null || line.Length == 0 || line[0] == '#') continue;

            var bandwidth = BandwidthPattern().Match(info);
            var resolution = ResolutionPattern().Match(info);
            var isH264 = H264Pattern().IsMatch(info);
            info = null;
            if (!bandwidth.Success || !Uri.TryCreate(baseUri, line, out var uri)) continue;

            var pixels = resolution.Success ? Number(resolution.Groups[1]) * Number(resolution.Groups[2]) : 0;
            var candidate = (Uri: uri, IsH264: isH264, Pixels: pixels, Bandwidth: Number(bandwidth.Groups[1]));
            if (best is not { } current || IsBetter(candidate, current)) best = candidate;
        }
        return best?.Uri;
    }

    private static bool IsBetter(
        (Uri Uri, bool IsH264, long Pixels, long Bandwidth) candidate,
        (Uri Uri, bool IsH264, long Pixels, long Bandwidth) current)
    {
        if (candidate.IsH264 != current.IsH264) return candidate.IsH264;
        if (candidate.Pixels == current.Pixels) return candidate.Bandwidth > current.Bandwidth;
        var candidateIsEnough = candidate.Pixels >= EnoughPixels;
        if (candidateIsEnough != (current.Pixels >= EnoughPixels)) return candidateIsEnough;
        return candidateIsEnough ? candidate.Pixels < current.Pixels : candidate.Pixels > current.Pixels;
    }

    private static long Number(Group group) =>
        long.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    [GeneratedRegex(@"(?<![A-Z-])BANDWIDTH=(\d+)")]
    private static partial Regex BandwidthPattern();

    [GeneratedRegex(@"RESOLUTION=(\d+)x(\d+)")]
    private static partial Regex ResolutionPattern();

    [GeneratedRegex("CODECS=\"avc1", RegexOptions.IgnoreCase)]
    private static partial Regex H264Pattern();
}
