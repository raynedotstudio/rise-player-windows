using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SessionLookupCacheTests
{
    [TestMethod]
    public async Task GetOrAddAsync_KeepsAnAnswerAndLooksItUpOnce()
    {
        var cache = new SessionLookupCache<string>();
        var lookups = 0;
        Task<string?> LookUp() { lookups++; return Task.FromResult<string?>("answer"); }

        Assert.AreEqual("answer", await cache.GetOrAddAsync("key", LookUp));
        Assert.AreEqual("answer", await cache.GetOrAddAsync("key", LookUp));
        Assert.AreEqual(1, lookups);
    }

    [TestMethod]
    public async Task GetOrAddAsync_SharesALookupStillRunning()
    {
        var cache = new SessionLookupCache<string>();
        var pending = new TaskCompletionSource<string?>();
        var lookups = 0;
        Task<string?> LookUp() { lookups++; return pending.Task; }

        var first = cache.GetOrAddAsync("key", LookUp);
        var second = cache.GetOrAddAsync("key", LookUp);
        pending.SetResult("answer");

        Assert.AreEqual("answer", await first);
        Assert.AreEqual("answer", await second);
        Assert.AreEqual(1, lookups);
    }

    [TestMethod]
    public async Task GetOrAddAsync_DoesNotKeepALookupThatGaveNoAnswer()
    {
        var cache = new SessionLookupCache<string>();
        var answers = new Queue<string?>(new string?[] { null, "answer" });
        Task<string?> LookUp() => Task.FromResult(answers.Dequeue());

        Assert.IsNull(await cache.GetOrAddAsync("key", LookUp));
        Assert.AreEqual("answer", await cache.GetOrAddAsync("key", LookUp));
    }

    [TestMethod]
    public async Task GetOrAddAsync_DoesNotKeepALookupThatFailed()
    {
        var cache = new SessionLookupCache<string>();

        // One fails after it has started, the other before its first await.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => cache.GetOrAddAsync("late", () => Task.FromException<string?>(new InvalidOperationException())));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => cache.GetOrAddAsync("early", () => throw new InvalidOperationException()));

        Assert.AreEqual("answer", await cache.GetOrAddAsync("late", () => Task.FromResult<string?>("answer")));
        Assert.AreEqual("answer", await cache.GetOrAddAsync("early", () => Task.FromResult<string?>("answer")));
    }

    [TestMethod]
    public async Task GetOrAddAsync_ACallerThatStopsWaitingLeavesTheLookupRunning()
    {
        var cache = new SessionLookupCache<string>();
        var pending = new TaskCompletionSource<string?>();
        using var leaving = new CancellationTokenSource();

        var waiting = cache.GetOrAddAsync("key", () => pending.Task, leaving.Token);
        leaving.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);

        pending.SetResult("answer");
        Assert.AreEqual("answer", await cache.GetOrAddAsync("key", () => Task.FromResult<string?>("another")));
    }

    [TestMethod]
    public async Task GetOrAddAsync_EmptiesAFullCache()
    {
        var cache = new SessionLookupCache<string>(capacity: 2);
        await cache.GetOrAddAsync("one", () => Task.FromResult<string?>("1"));
        await cache.GetOrAddAsync("two", () => Task.FromResult<string?>("2"));
        // A key already kept is answered without making room.
        Assert.AreEqual("1", await cache.GetOrAddAsync("one", () => Task.FromResult<string?>("again")));

        await cache.GetOrAddAsync("three", () => Task.FromResult<string?>("3"));

        Assert.AreEqual("again", await cache.GetOrAddAsync("one", () => Task.FromResult<string?>("again")));
        Assert.AreEqual("3", await cache.GetOrAddAsync("three", () => Task.FromResult<string?>("again")));
    }

    [TestMethod]
    public async Task Remove_ForgetsAnAnswer()
    {
        var cache = new SessionLookupCache<string>();
        await cache.GetOrAddAsync("key", () => Task.FromResult<string?>("old"));

        cache.Remove("key");

        Assert.AreEqual("new", await cache.GetOrAddAsync("key", () => Task.FromResult<string?>("new")));
    }

    [TestMethod]
    public async Task GetOrAddAsync_ComparesKeysAsItIsTold()
    {
        var cache = new SessionLookupCache<string>(comparer: StringComparer.OrdinalIgnoreCase);
        await cache.GetOrAddAsync("Key", () => Task.FromResult<string?>("answer"));

        Assert.AreEqual("answer", await cache.GetOrAddAsync("KEY", () => Task.FromResult<string?>("another")));
    }
}
