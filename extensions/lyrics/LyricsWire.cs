using System.Collections.Generic;
using System.Linq;
using Rise.Lyrics;

namespace Rise.Lyrics;

// JSON shape of a lyric line on the wire. Kept separate from LyricLine so the message format stays stable.
internal sealed record LyricLineDto(long TimeMs, string Text, bool HasTimestamp, IReadOnlyList<LyricWordDto>? Words)
{
    public bool HasWordTiming => Words is { Count: > 0 };
}

internal sealed record LyricWordDto(long TimeMs, string Text);

// Snapshot of the player's lyric state, sent whenever it changes.
internal sealed record LyricsStateDto(
    IReadOnlyList<LyricLineDto> DisplayLines,
    bool IsLoading,
    bool HasMedia,
    string Source,
    string SourceName,
    string SourceUrl,
    string VideoId,
    string Submitter,
    string SubmitterKeyId);

internal static class LyricsWire
{
    internal static IReadOnlyList<LyricLineDto> ToDto(IReadOnlyList<LyricLine> lines) =>
        lines.Select(l => new LyricLineDto(
            l.TimeMs,
            l.Text,
            l.HasTimestamp,
            l.HasWordTiming ? l.Words.Select(w => new LyricWordDto(w.TimeMs, w.Text)).ToArray() : null)).ToArray();
}
