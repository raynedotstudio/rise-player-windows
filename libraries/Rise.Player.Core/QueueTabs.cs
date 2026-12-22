namespace Rise.App.Player;

/// <summary>The lists of the queue panel. Album holds the queue's other songs from the album playing.</summary>
public enum QueueTab { UpNext, History, Album }

/// <summary>The order the user keeps the queue panel's tabs in.</summary>
public static class QueueTabs
{
    /// <summary>
    /// Reads a saved order. Names it does not know are dropped and tabs it leaves out follow in their usual order, so
    /// every tab is there exactly once whatever was saved.
    /// </summary>
    public static IReadOnlyList<QueueTab> Parse(string? saved) =>
        (saved ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(name => Enum.IsDefined(typeof(QueueTab), name))
            .Select(Enum.Parse<QueueTab>)
            .Concat(Enum.GetValues<QueueTab>())
            .Distinct()
            .ToArray();

    public static string Format(IEnumerable<QueueTab> tabs) => string.Join(',', tabs);
}
