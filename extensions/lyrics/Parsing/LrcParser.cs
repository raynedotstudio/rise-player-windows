using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rise.Lyrics;

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"<(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?>")]
    private static partial Regex WordTimestampRegex();

    [GeneratedRegex(@"^\[offset:([+-]?\d+)\]$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetRegex();

    [GeneratedRegex(@"^\[[a-zA-Z]+:.*\]$")]
    private static partial Regex MetadataTagRegex();

    public static IReadOnlyList<LyricLine> Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return Array.Empty<LyricLine>();

        long offsetMs = 0;
        var timed = new List<LyricLine>();
        var untimed = new List<LyricLine>();

        foreach (var raw in content.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var offsetMatch = OffsetRegex().Match(line);
            if (offsetMatch.Success && long.TryParse(offsetMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOffset))
            {
                offsetMs = parsedOffset;
                continue;
            }

            var matches = TimestampRegex().Matches(line);
            if (matches.Count > 0)
            {
                var body = TimestampRegex().Replace(line, "").Trim();
                var words = ParseWords(body, offsetMs);
                var cleanText = WordTimestampRegex().Replace(body, "").Trim();
                if (cleanText.Length == 0) cleanText = "♪";

                foreach (Match m in matches)
                {
                    var lineTimeMs = ParseMatchTimeMs(m, offsetMs);
                    var lineWords = matches.Count == 1
                        ? words
                        : words.Select(w => new LyricWord(Math.Max(0, w.TimeMs + (lineTimeMs - ParseMatchTimeMs(matches[0], offsetMs))), w.Text)).ToArray();
                    timed.Add(new LyricLine(lineTimeMs, cleanText, hasTimestamp: true, lineWords));
                }
            }
            else if (!MetadataTagRegex().IsMatch(line))
            {
                var clean = WordTimestampRegex().Replace(line, "").Trim();
                if (clean.Length > 0) untimed.Add(new LyricLine(0, clean, hasTimestamp: false));
            }
        }

        if (timed.Count > 0)
            return timed.OrderBy(l => l.TimeMs).ToArray();

        return untimed;
    }

    private static IReadOnlyList<LyricWord> ParseWords(string body, long offsetMs)
    {
        var wordMatches = WordTimestampRegex().Matches(body);
        if (wordMatches.Count == 0) return Array.Empty<LyricWord>();

        var words = new List<LyricWord>(wordMatches.Count + 1);
        if (wordMatches[0].Index > 0)
        {
            var prefix = body[..wordMatches[0].Index];
            if (!string.IsNullOrEmpty(prefix))
                words.Add(new LyricWord(0, prefix));
        }

        for (var i = 0; i < wordMatches.Count; i++)
        {
            var m = wordMatches[i];
            var timeMs = ParseMatchTimeMs(m, offsetMs);
            var textStart = m.Index + m.Length;
            var textEnd = i + 1 < wordMatches.Count ? wordMatches[i + 1].Index : body.Length;
            var segment = body[textStart..textEnd];
            if (segment.Length > 0)
                words.Add(new LyricWord(timeMs, segment));
        }

        return words;
    }

    private static long ParseMatchTimeMs(Match m, long offsetMs)
    {
        var min = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var sec = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        long ms = 0;
        if (m.Groups[3].Success)
        {
            var frac = m.Groups[3].Value;
            ms = frac.Length switch
            {
                1 => long.Parse(frac, CultureInfo.InvariantCulture) * 100,
                2 => long.Parse(frac, CultureInfo.InvariantCulture) * 10,
                _ => long.Parse(frac[..3], CultureInfo.InvariantCulture)
            };
        }
        return Math.Max(0, min * 60_000 + sec * 1_000 + ms + offsetMs);
    }

    public static string Format(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count == 0) return string.Empty;

        var formatted = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            if (!line.HasTimestamp) continue;
            var time = TimeSpan.FromMilliseconds(Math.Max(0, line.TimeMs));
            formatted.Add(string.Create(CultureInfo.InvariantCulture, $"[{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 10:00}]{line.Text}"));
        }
        return string.Join("\n", formatted);
    }
}
