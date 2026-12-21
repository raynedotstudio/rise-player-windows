namespace Rise.Library;

public enum LibraryHubKind
{
    Songs,
    Albums,
    Artists,
    Videos,
}

// Pure rules shared by the hub pages. Kept free of WinUI types so they can be unit tested.
public static class LibraryHubRules
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".flv", ".3gp", ".ts",
    };

    public static bool IsVideo(IndexedMediaItem item) => VideoExtensions.Contains(item.Extension);

    // Summary line for artist pages, joined with middle dots. Genre is omitted when unknown.
    public static string StatsText(int songCount, int albumCount, string? genre, TimeSpan runtime)
    {
        var songs = songCount == 1 ? "1 song" : $"{songCount} songs";
        var albums = albumCount == 1 ? "1 album" : $"{albumCount} albums";
        var parts = new List<string> { songs, albums };
        if (!string.IsNullOrWhiteSpace(genre)) parts.Add(genre);
        parts.Add(RuntimeLabel(runtime));
        return string.Join(" \u00B7 ", parts);
    }

    public static string RuntimeLabel(TimeSpan runtime) =>
        runtime.TotalHours >= 1
            ? $"{(int)runtime.TotalHours} hr {runtime.Minutes} min"
            : $"{(int)runtime.TotalMinutes} min";
}
