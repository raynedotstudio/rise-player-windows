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

// Looks up aggregated lyrics on lrcmux (https://api.lrcmux.dev), preferring word-level timing and falling back to line-level sync.
public static class LrcmuxLyrics
{
    private const string GetUrl = "https://api.lrcmux.dev/get";

    public sealed record Result(IReadOnlyList<LyricLine> Lines, string SyncedText, string SourceName, string SourceUrl);

    public static async Task<Result?> TryFetchAsync(
        string title,
        string artist,
        string album,
        int durationSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;

        try
        {
            var duration = durationSeconds is >= 1 and <= 3600
                ? durationSeconds.ToString(CultureInfo.InvariantCulture)
                : null;
            var url = OnlineLyricsClient.BuildUrl(
                GetUrl,
                ("title", title),
                ("artist", artist),
                ("album", album),
                ("duration", duration),
                ("format", "json"));

            var json = await OnlineLyricsClient.TryGetStringAsync(url, cancellationToken);
            if (json == null) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var sourceName = "";
            var sourceUrl = "";
            if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                if (meta.TryGetProperty("instrumental", out var instrumental) && instrumental.ValueKind == JsonValueKind.True)
                    return null;

                if (meta.TryGetProperty("level", out var levelEl) &&
                    levelEl.ValueKind == JsonValueKind.String &&
                    string.Equals(levelEl.GetString(), "none", StringComparison.OrdinalIgnoreCase))
                    return null;

                if (meta.TryGetProperty("source", out var sourceEl) &&
                    sourceEl.ValueKind == JsonValueKind.Object)
                {
                    if (sourceEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        sourceName = nameEl.GetString() ?? "";
                    if (sourceEl.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
                        sourceUrl = urlEl.GetString() ?? "";
                }
            }

            if (!root.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
                return null;

            var lines = ParseLines(linesEl);
            if (lines.Count == 0) return null;

            return new Result(lines, LrcParser.Format(lines), sourceName, sourceUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Includes HttpClient timeouts, which also arrive as cancellations. A slow provider counts as no match, so the next one is still tried.
            Debug.WriteLine($"lrcmux lookup failed: {ex.Message}");
            return null;
        }
    }

    private static IReadOnlyList<LyricLine> ParseLines(JsonElement linesElement)
    {
        var lines = new List<LyricLine>();
        foreach (var lineEl in linesElement.EnumerateArray())
        {
            if (lineEl.ValueKind != JsonValueKind.Object) continue;
            if (!lineEl.TryGetProperty("start", out var startEl) || startEl.ValueKind != JsonValueKind.Number) continue;
            if (!lineEl.TryGetProperty("text", out var textEl) || textEl.ValueKind != JsonValueKind.String) continue;

            var text = textEl.GetString() ?? "";
            if (string.IsNullOrWhiteSpace(text)) continue;

            var startMs = Math.Max(0, startEl.GetInt64());
            var words = ParseWords(lineEl);
            lines.Add(new LyricLine(startMs, text, hasTimestamp: true, words));
        }

        return lines.OrderBy(l => l.TimeMs).ToArray();
    }

    private static IReadOnlyList<LyricWord>? ParseWords(JsonElement lineElement)
    {
        if (!lineElement.TryGetProperty("words", out var wordsEl) || wordsEl.ValueKind != JsonValueKind.Array)
            return null;

        var words = new List<LyricWord>();
        foreach (var wordEl in wordsEl.EnumerateArray())
        {
            if (wordEl.ValueKind != JsonValueKind.Object) continue;
            if (!wordEl.TryGetProperty("start", out var startEl) || startEl.ValueKind != JsonValueKind.Number) continue;
            if (!wordEl.TryGetProperty("text", out var textEl) || textEl.ValueKind != JsonValueKind.String) continue;

            var text = textEl.GetString();
            if (string.IsNullOrEmpty(text)) continue;

            words.Add(new LyricWord(Math.Max(0, startEl.GetInt64()), text));
        }

        return words.Count > 0 ? words.ToArray() : null;
    }
}
