using System.Collections.Generic;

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

/// <summary>One row of the lyrics panel. Either every row of a song is timed, in order, or none is.</summary>
internal sealed record LyricRow(LyricRowKind Kind, string Text, long StartMs, long EndMs, bool IsTimed, IReadOnlyList<TimedWord> Words);

/// <summary>Where a song's lyrics came from, for the credit under them. Everything is empty for a file's own lyrics.</summary>
internal sealed record LyricsCredit(
    string Source = "",
    string SourceName = "",
    string SourceUrl = "",
    string Submitter = "",
    string SubmitterKeyId = "",
    string VideoId = "")
{
    internal const string Unison = "Unison";
    internal const string Lrcmux = "lrcmux";
}

/// <summary>A song's lyrics as they are shown.</summary>
/// <param name="Text">The words alone, a line each.</param>
/// <param name="SyncedText">What to write into the song's file; empty when there is nothing to.</param>
internal sealed record LyricsSheet(IReadOnlyList<LyricRow> Rows, string Text, bool IsTimed, LyricsCredit Credit, string SyncedText)
{
    internal static LyricsSheet Empty { get; } = new([], "", IsTimed: false, new LyricsCredit(), "");
}

/// <summary>
/// A person or group and everything they did, within one group of credits. A role is a string key ("Producer") or an
/// instrument's own name.
/// </summary>
internal sealed record CreditedPerson(string Name, IReadOnlyList<string> Roles);

/// <summary>Everyone who made a song: who performs it, who wrote it, and who produced and engineered it.</summary>
/// <param name="FromMusicBrainz">Whether MusicBrainz supplied any of them, which is then said under them.</param>
internal sealed record SongPeople(
    IReadOnlyList<CreditedPerson> Performers, IReadOnlyList<CreditedPerson> Writers, IReadOnlyList<CreditedPerson> Production, bool FromMusicBrainz)
{
    internal static SongPeople None { get; } = new([], [], [], FromMusicBrainz: false);

    internal bool IsEmpty => Performers.Count + Writers.Count + Production.Count == 0;
}

/// <summary>What the panel shows: the lyrics of a song, or that they are being looked for.</summary>
internal sealed record LyricsState(LyricsSheet Sheet, bool IsLoading = false)
{
    internal IReadOnlyList<LyricRow> Rows => Sheet.Rows;

    internal LyricsCredit Credit => Sheet.Credit;

    /// <summary>Who made the song. They take longer to find, so they join lyrics that already show.</summary>
    internal SongPeople People { get; init; } = SongPeople.None;

    internal static LyricsState Empty { get; } = new(LyricsSheet.Empty);

    internal static LyricsState Loading { get; } = Empty with { IsLoading = true };

    /// <summary>The last timed row that has started, or -1 before the first.</summary>
    internal int ActiveIndex(double positionMs)
    {
        if (Rows.Count == 0 || !Rows[0].IsTimed) return -1;
        int low = 0, high = Rows.Count - 1, active = -1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (Rows[middle].StartMs <= positionMs)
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
}
