using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.Lyrics.Online;

namespace Rise.Lyrics;

// Looks up lyrics on LRCLIB (https://lrclib.net), preferring word-level timing and falling back to line-level LRC.
public static class OnlineLyrics
{
    private const string GetUrl = "https://lrclib.net/api/get";

    public sealed record Result(IReadOnlyList<LyricLine> Lines, string SyncedText);

    // Returns the lines of LRCLIB's plain (unsynced) lyrics for the track, which keep the spaces between words. Used as a spacing reference.
    // durationSeconds is optional; LRCLIB uses it to pick the closest match when given.
    public static async Task<IReadOnlyList<string>?> TryFetchPlainLinesAsync(string title, string artist, string album, int durationSeconds = 0, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;

        try
        {
            var json = await OnlineLyricsClient.TryGetStringAsync(BuildUrl(title, artist, album, durationSeconds), cancellationToken);
            if (json == null) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.TryGetProperty("plainLyrics", out var plain) && plain.ValueKind == JsonValueKind.String
                ? plain.GetString()?.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries)
                : null;
        }
        catch (Exception ex)
        {
            // Any failure, cancellation included, only means there is no spacing reference. The caller checks for cancellation itself.
            Debug.WriteLine($"LRCLIB plain lookup failed: {ex.Message}");
            return null;
        }
    }

    // durationSeconds is optional; LRCLIB uses it to pick the closest match when given.
    public static async Task<Result?> TryFetchAsync(string title, string artist, string album, int durationSeconds = 0, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;

        try
        {
            var json = await OnlineLyricsClient.TryGetStringAsync(BuildUrl(title, artist, album, durationSeconds), cancellationToken);
            if (json == null) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("instrumental", out var instrumental) && instrumental.ValueKind == JsonValueKind.True)
                return null;

            var synced = root.TryGetProperty("syncedLyrics", out var syncedEl) && syncedEl.ValueKind == JsonValueKind.String
                ? syncedEl.GetString() ?? ""
                : "";

            if (root.TryGetProperty("hasWordSync", out var hasWordSync) && hasWordSync.ValueKind == JsonValueKind.True &&
                root.TryGetProperty("lyricsfile", out var lyricsfile) && lyricsfile.ValueKind == JsonValueKind.String)
            {
                var wordLines = LyricsfileParser.Parse(lyricsfile.GetString());
                if (wordLines.Any(l => l.HasWordTiming))
                    return new Result(wordLines, synced);
            }

            if (string.IsNullOrWhiteSpace(synced)) return null;
            var lines = LrcParser.Parse(synced);
            return lines.Count == 0 ? null : new Result(lines, synced);
        }
        catch (Exception ex)
        {
            // Any failure, cancellation included, counts as no match. The caller checks for cancellation itself.
            Debug.WriteLine($"LRCLIB lookup failed: {ex.Message}");
            return null;
        }
    }

    private static string BuildUrl(string title, string artist, string album, int durationSeconds) =>
        OnlineLyricsClient.BuildUrl(
            GetUrl,
            ("track_name", title),
            ("artist_name", artist),
            ("album_name", album),
            ("duration", durationSeconds is >= 1 and <= 3600 ? durationSeconds.ToString(CultureInfo.InvariantCulture) : null));
}
