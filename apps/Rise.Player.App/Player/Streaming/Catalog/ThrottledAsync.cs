using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>Runs one request per item, a few at a time, so a long list does not send a service hundreds at once.</summary>
internal static class ThrottledAsync
{
    /// <summary>What <paramref name="select"/> gives for each item, in the items' order.</summary>
    internal static async Task<TResult[]> SelectAsync<T, TResult>(
        IReadOnlyList<T> items, int atOnce, Func<T, Task<TResult>> select, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(atOnce, atOnce);
        return await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await select(item).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
    }
}
