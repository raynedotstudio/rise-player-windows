using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.Lyrics;

internal enum LyricRowKind
{
    Line,
    /// <summary>A stretch with nothing sung, such as the intro.</summary>
    Interlude
}

/// <summary>
/// A word, or a syllable of one, and when it is sung. <paramref name="EndsWord"/> is false for a syllable with more of
/// its word to come, which must stay on the same line.
/// </summary>
internal sealed record TimedWord(string Text, long StartMs, long EndMs, bool EndsWord);

/// <summary>One row of the lyrics panel. A row that is not timed is never the current one.</summary>
internal sealed record LyricRow(LyricRowKind Kind, string Text, long StartMs, long EndMs, bool IsTimed, IReadOnlyList<TimedWord> Words);

/// <summary>
/// Works out the panel's rows from the lines of a lyric file: how long each line and word lasts, which files leave out,
/// and where the singing stops for long enough to show it.
/// </summary>
internal static class LyricTimeline
{
    // A shorter pause passes before there is anything to see.
    private const long MinInterludeMs = 4_000;
    // How long a word is sung for, at most, when the next one does not come sooner. Longer words take longer.
    private const long WordBaseMs = 450;
    private const long WordPerLetterMs = 160;
    // How long a line without word times takes to sing, roughly.
    private const long LineBaseMs = 2_000;
    private const long LinePerLetterMs = 90;

    internal static IReadOnlyList<LyricRow> Build(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count == 0) return [];
        var rows = new List<LyricRow>(lines.Count + 4);
        var timed = lines.Where(line => line.HasTimestamp).OrderBy(line => line.TimeMs).ToArray();
        if (timed.Length == 0)
        {
            rows.AddRange(lines.Select(line => new LyricRow(LyricRowKind.Line, line.Text, 0, 0, IsTimed: false, [])));
        }
        else
        {
            var sungUntil = 0L;
            for (var i = 0; i < timed.Length; i++)
            {
                var line = timed[i];
                // Files mark an instrumental with a note or an empty line. The time until the next words says it all.
                if (IsSilent(line.Text)) continue;
                AddInterlude(rows, sungUntil, line.TimeMs);

                var next = i + 1 < timed.Length ? timed[i + 1].TimeMs : long.MaxValue;
                var words = TimeWords(line.Words, next);
                sungUntil = Math.Min(next, words.Count > 0 ? words[^1].EndMs : line.TimeMs + LineBaseMs + (line.Text.Length * LinePerLetterMs));
                rows.Add(new LyricRow(LyricRowKind.Line, line.Text, line.TimeMs, sungUntil, IsTimed: true, words));
            }
        }
        return rows;
    }

    /// <summary>The last timed row that has started, or -1 before the first.</summary>
    internal static int ActiveIndex(IReadOnlyList<LyricRow> rows, double positionMs)
    {
        // Either every row is timed, in order, or none is.
        if (rows.Count == 0 || !rows[0].IsTimed) return -1;
        int low = 0, high = rows.Count - 1, active = -1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (rows[middle].StartMs <= positionMs)
            {
                active = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return active;
    }

    private static void AddInterlude(List<LyricRow> rows, long from, long until)
    {
        if (until - from >= MinInterludeMs) rows.Add(new LyricRow(LyricRowKind.Interlude, "", from, until, IsTimed: true, []));
    }

    private static IReadOnlyList<TimedWord> TimeWords(IReadOnlyList<LyricWord> words, long nextLineMs)
    {
        // A space on its own only marks where the word before it ends.
        var timed = new List<TimedWord>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            var text = words[i].Text.Trim();
            if (text.Length == 0) continue;
            var next = words.Skip(i + 1).FirstOrDefault(word => !string.IsNullOrWhiteSpace(word.Text));
            var start = words[i].TimeMs;
            var end = Math.Min(next?.TimeMs ?? nextLineMs, start + WordBaseMs + (text.Length * WordPerLetterMs));
            var endsWord = next is null || char.IsWhiteSpace(words[i].Text[^1]) || char.IsWhiteSpace(words[i + 1].Text.FirstOrDefault());
            timed.Add(new TimedWord(text, start, Math.Max(start, end), endsWord));
        }
        return timed;
    }

    private static bool IsSilent(string text) => text.All(c => char.IsWhiteSpace(c) || c is '♪' or '♫' or '.' or '…');
}
