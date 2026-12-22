using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using System.Xml;
using System.Xml.Linq;
using Rise.Lyrics.Online;

namespace Rise.Lyrics;

// Looks up community-synced lyrics on Unison (https://docs.betterlyrics.org/unison). Attribution is shown in the lyrics panel.
public static class UnisonLyrics
{
    private const string LookupUrl = "https://unison.betterlyrics.org/lyrics";

    public sealed record Result(IReadOnlyList<LyricLine> Lines, string Submitter, string SubmitterKeyId, string VideoId);

    public static async Task<Result?> TryFetchAsync(string title, string artist, string album, Func<CancellationToken, Task<IReadOnlyList<string>?>>? fetchReferenceLines, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist)) return null;

        try
        {
            var url = OnlineLyricsClient.BuildUrl(
                LookupUrl,
                ("song", title),
                ("artist", artist),
                ("album", album));
            var json = await GetWithRetryAsync(url, cancellationToken);
            if (json == null) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) return null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;

            var format = data.TryGetProperty("format", out var formatEl) ? formatEl.GetString() : null;
            var lyrics = data.TryGetProperty("lyrics", out var lyricsEl) ? lyricsEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(lyrics)) return null;

            var submitter = "";
            var keyId = "";
            if (data.TryGetProperty("submitter", out var submitterEl) && submitterEl.ValueKind == JsonValueKind.Object)
            {
                if (submitterEl.TryGetProperty("displayName", out var nameEl)) submitter = nameEl.GetString() ?? "";
                if (submitterEl.TryGetProperty("keyId", out var keyEl)) keyId = keyEl.GetString() ?? "";
            }
            var videoId = data.TryGetProperty("videoId", out var vidEl) ? vidEl.GetString() ?? "" : "";

            IReadOnlyList<LyricLine> lines;
            if (format == "ttml")
            {
                IReadOnlyList<string>? referenceLines = null;
                if (fetchReferenceLines != null && NeedsSpacingReference(lyrics))
                    referenceLines = await fetchReferenceLines(cancellationToken);
                lines = ParseTtml(lyrics, referenceLines);
            }
            else if (format == "lrc")
            {
                lines = LrcParser.Parse(lyrics);
            }
            else
            {
                lines = Array.Empty<LyricLine>();
            }
            return lines.Count == 0 ? null : new Result(lines, submitter, keyId, videoId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Includes HttpClient timeouts, which also arrive as cancellations. A slow provider counts as no match, so the next one is still tried.
            Debug.WriteLine($"Unison lookup failed: {ex.Message}");
            return null;
        }
    }

    private static bool NeedsSpacingReference(string ttml)
    {
        try
        {
            var doc = XDocument.Parse(ttml);
            XNamespace ns = "http://www.w3.org/ns/ttml";
            foreach (var p in doc.Descendants(ns + "p"))
            {
                if (p.Elements(ns + "span").Any())
                {
                    var text = string.Join(" ", p.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    if (text.Length > 0 && !text.Any(char.IsWhiteSpace)) return true;
                }
            }
        }
        catch (XmlException)
        {
            // ParseTtml gives no lines for malformed XML, so spacing does not matter.
        }
        return false;
    }

    // Unison returns 503 with Retry-After while it is still matching a new id. Retry a few times, then give up.
    private static async Task<string?> GetWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        if (!NetworkStatus.HasInternetAccess()) return null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await OnlineLyricsClient.Http.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync(cancellationToken);
            if ((int)response.StatusCode != 503) return null;

            var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
            await Task.Delay(delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay, cancellationToken);
        }
        return null;
    }

    // Reads TTML <p> lines and their <span> words. Lines without any timed text are skipped.
    // referenceLines are spaced lyric lines from LRCLIB, used to restore word boundaries on no-space lines.
    public static IReadOnlyList<LyricLine> ParseTtml(string ttml, IReadOnlyList<string>? referenceLines = null)
    {
        var lines = new List<LyricLine>();
        XDocument doc;
        try { doc = XDocument.Parse(ttml); }
        catch (XmlException) { return lines; }

        var reference = BuildReferenceMap(referenceLines);

        XNamespace ns = "http://www.w3.org/ns/ttml";
        foreach (var p in doc.Descendants(ns + "p"))
        {
            var begin = ParseTime(p.Attribute("begin")?.Value);
            if (begin == null) continue;

            var words = new List<LyricWord>();
            foreach (var span in p.Elements(ns + "span"))
            {
                var wordStart = ParseTime(span.Attribute("begin")?.Value);
                var wordText = span.Value;
                if (wordStart == null || string.IsNullOrEmpty(wordText)) continue;
                words.Add(new LyricWord(wordStart.Value, wordText));
            }

            var text = string.Join(" ", p.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length == 0) continue;

            if (!text.Any(char.IsWhiteSpace) && words.Count > 0)
            {
                // Source line has no spaces: segment it, then put a trailing space on each syllable that ends a word.
                var spaced = FindReferenceText(reference, text);
                if (spaced != null)
                {
                    text = spaced;
                    words = SpaceSyllables(spaced, words);
                }
            }

            lines.Add(new LyricLine(begin.Value, text, true, words.Count > 0 ? words : null));
        }

        return lines.OrderBy(l => l.TimeMs).ToArray();
    }

    // Keys reference lines by their letters and digits only, so punctuation and case differences still match.
    private static Dictionary<string, string> BuildReferenceMap(IReadOnlyList<string>? referenceLines)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (referenceLines == null) return map;
        foreach (var line in referenceLines)
        {
            var key = LetterKey(line);
            if (key.Length > 0 && !map.ContainsKey(key)) map[key] = line.Trim();
        }
        return map;
    }

    private static string? FindReferenceText(Dictionary<string, string> reference, string unspacedLine) =>
        reference.TryGetValue(LetterKey(unspacedLine), out var spaced) ? spaced : null;

    private static string LetterKey(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // Appends a space to each syllable that ends a word in the segmented line. Letters are matched in order.
    private static List<LyricWord> SpaceSyllables(string segmentedLine, List<LyricWord> syllables)
    {
        var result = new List<LyricWord>(syllables.Count);
        var pos = 0;
        foreach (var syllable in syllables)
        {
            var letters = syllable.Text.Where(char.IsLetterOrDigit).ToArray();
            var endsWord = false;
            foreach (var c in letters)
            {
                while (pos < segmentedLine.Length && !char.IsLetterOrDigit(segmentedLine[pos])) pos++;
                if (pos < segmentedLine.Length) pos++;
            }
            if (pos < segmentedLine.Length && char.IsWhiteSpace(segmentedLine[pos])) endsWord = true;
            var text = endsWord && !char.IsWhiteSpace(syllable.Text[^1]) ? syllable.Text + " " : syllable.Text;
            result.Add(new LyricWord(syllable.TimeMs, text));
        }
        return result;
    }

    // Accepts TTML clock times: "h:mm:ss.fff", "m:ss.fff" or plain seconds "12.5".
    public static long? ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split(':');
        if (parts.Length > 3) return null;
        if (!double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return null;
        double total = seconds;
        if (parts.Length >= 2 && long.TryParse(parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)) total += minutes * 60;
        else if (parts.Length >= 2) return null;
        if (parts.Length == 3 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours)) total += hours * 3600;
        else if (parts.Length == 3) return null;
        return (long)Math.Round(total * 1000);
    }
}
