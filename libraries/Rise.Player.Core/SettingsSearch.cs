using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What the settings search knows about one setting.</summary>
/// <param name="Title">Its name on the page.</param>
/// <param name="Details">Its description, and the choices it offers.</param>
/// <param name="Section">The headings it is under.</param>
public sealed record SettingsSearchEntry(string Title, string Details = "", string Section = "");

/// <summary>
/// Finds settings from inexact words: misspelt, half typed, run together, in any order, or another word for the same
/// thing ("dark mode" finds Theme).
/// </summary>
public static class SettingsSearch
{
    /// <summary>The places in <paramref name="entries"/> of the settings that match, best first; empty when nothing does.</summary>
    public static IReadOnlyList<int> Find(string query, IReadOnlyList<SettingsSearchEntry> entries, int limit = 8) =>
        Ask("settings.search", With("query", query).Add("entries", entries, Json.IReadOnlyListSettingsSearchEntry).Add("limit", limit), Json.Int32Array)!;
}
