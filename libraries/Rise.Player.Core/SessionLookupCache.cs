using System.Collections.Concurrent;

namespace Rise.App.Player;

/// <summary>
/// Answers kept for the session, by key. Callers that ask for the same key share one lookup, which runs to its end
/// even when the caller that started it stops waiting, so its answer is there for the next. A lookup that gave no
/// answer (null) or failed is not kept: asking again tries again.
/// </summary>
public sealed class SessionLookupCache<T> where T : class
{
    private readonly ConcurrentDictionary<string, Lazy<Task<T?>>> lookups;
    private readonly int capacity;

    /// <summary>
    /// A cache of at most <paramref name="capacity"/> answers. A full cache is emptied, not trimmed: what was dropped
    /// is only looked up again when it is next asked for.
    /// </summary>
    public SessionLookupCache(int capacity = 256, StringComparer? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.capacity = capacity;
        lookups = new ConcurrentDictionary<string, Lazy<Task<T?>>>(comparer ?? StringComparer.Ordinal);
    }

    /// <summary>
    /// The answer for <paramref name="key"/>: the one kept, or else <paramref name="lookUp"/>'s.
    /// <paramref name="cancellationToken"/> stops this caller waiting; it does not stop the lookup.
    /// </summary>
    public Task<T?> GetOrAddAsync(string key, Func<Task<T?>> lookUp, CancellationToken cancellationToken = default)
    {
        if (lookups.TryGetValue(key, out var earlier))
        {
            if (!GaveNoAnswer(earlier)) return earlier.Value.WaitAsync(cancellationToken);
            lookups.TryRemove(KeyValuePair.Create(key, earlier));
        }
        if (lookups.Count >= capacity) lookups.Clear();
        // The Lazy makes sure two callers racing for a new key start one lookup between them.
        return lookups.GetOrAdd(key, _ => new Lazy<Task<T?>>(() => RunAsync(lookUp))).Value.WaitAsync(cancellationToken);
    }

    /// <summary>Forgets the answer for <paramref name="key"/>, so the next caller looks it up afresh.</summary>
    public void Remove(string key) => lookups.TryRemove(key, out _);

    /// <summary>Forgets every answer.</summary>
    public void Clear() => lookups.Clear();

    // A lookup that throws before its first await fails its task like any other failure, where the Lazy would
    // otherwise keep the exception and throw it at every later caller.
    private static async Task<T?> RunAsync(Func<Task<T?>> lookUp) => await lookUp().ConfigureAwait(false);

    private static bool GaveNoAnswer(Lazy<Task<T?>> lookup)
    {
        var task = lookup.Value;
        return task.IsCompleted && !(task.IsCompletedSuccessfully && task.Result is not null);
    }
}
