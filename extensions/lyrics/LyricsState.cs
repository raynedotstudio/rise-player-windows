using System.Collections.Generic;

namespace Rise.Lyrics;

/// <summary>Where a song's lyrics came from, for the credit under them. Everything is empty for a file's own lyrics.</summary>
internal sealed record LyricsCredit(
    string Source = "",
    string SourceName = "",
    string SourceUrl = "",
    string Submitter = "",
    string SubmitterKeyId = "",
    string VideoId = "")
{
    internal static LyricsCredit None { get; } = new();
}

/// <summary>What the panel shows: the rows of a song, or that they are being looked for.</summary>
internal sealed record LyricsState(IReadOnlyList<LyricRow> Rows, LyricsCredit Credit, bool IsLoading)
{
    /// <summary>Who made the song. They take longer to find, so they join lyrics that already show.</summary>
    internal SongCredits People { get; init; } = SongCredits.None;

    internal static LyricsState Empty { get; } = new([], LyricsCredit.None, IsLoading: false);

    internal static LyricsState Loading { get; } = Empty with { IsLoading = true };
}
