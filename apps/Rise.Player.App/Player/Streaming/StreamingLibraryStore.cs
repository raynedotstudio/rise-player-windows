using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal static class StreamingLibraryStatusText
{
    /// <summary>How far a read has come, in words. The service only says how many songs there are once it answers.</summary>
    internal static string ReadingText(this StreamingLibraryStatus status) => status.Provider is not { } provider ? ""
        : status.Total > 0 ? Strings.Format("Notice_ReadingLibrary.Text", StreamingProviderNames.Of(provider), Math.Min(status.SongCount, status.Total).ToString("N0"), status.Total.ToString("N0"))
        : Strings.Format("Settings_StreamingLibrary_Reading", StreamingProviderNames.Of(provider), status.SongCount.ToString("N0"));
}

/// <summary>
/// The songs saved in the libraries of the streaming services, which the fused library adds to the local one. The
/// shared client reads and keeps them; this tells it what the settings say, and tells the pages on the UI thread.
/// </summary>
internal static class StreamingLibraryStore
{
    private static IUiDispatcher? dispatcher;
    private static int version;

    /// <summary>Raised on the UI thread after the fused songs change, so library pages and search can re-read the catalog.</summary>
    internal static event EventHandler? Changed;

    /// <summary>Raised on the UI thread when <see cref="Status"/> changes.</summary>
    internal static event EventHandler? StatusChanged;

    /// <summary>
    /// What the fused library is doing now. Reading a large library takes a while, so its progress is shown. A service
    /// gives many songs at a time; they are counted here one by one, over about the time the next ones take to come.
    /// </summary>
    internal static StreamingLibraryStatus Status => counted ?? StreamingShell.Client.LibraryStatus;

    private static readonly TimeSpan CountEvery = TimeSpan.FromMilliseconds(66);
    private static readonly TimeSpan ShortestCount = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan LongestCount = TimeSpan.FromSeconds(4);
    private static StreamingLibraryStatus? counted;
    private static DispatcherQueueTimer? counter;
    private static int countFrom;
    private static int countTo;
    private static long countStarted;
    private static TimeSpan countTakes = ShortestCount;

    /// <summary>Changes whenever the fused songs may have, so the catalog knows to rebuild.</summary>
    internal static int Version => Volatile.Read(ref version);

    /// <summary>The services whose songs are in the library now; empty when the fused library adds none.</summary>
    internal static IReadOnlyList<StreamingProvider> Providers => StreamingShell.Client.FusedProviders;

    /// <summary>The cover of a fused song, for rows that only know its path.</summary>
    internal static string? CoverOf(string path) => StreamingShell.Client.LibraryCover(path);

    /// <summary>Loads the saved library, which is read again when it is out of date. Call once, on the UI thread, at startup.</summary>
    internal static void Start(IUiDispatcher uiDispatcher)
    {
        dispatcher = uiDispatcher;
        counter = DispatcherQueue.GetForCurrentThread().CreateTimer();
        counter.Interval = CountEvery;
        counter.Tick += (_, _) => CountOn();
        StreamingShell.Client.LibraryChanged += OnLibraryChanged;
        StreamingShell.Client.LibraryStatusChanged += OnStatusChanged;
        _ = Task.Run(SettingsChanged);
    }

    /// <summary>Call after streaming or saved artwork is turned on or off.</summary>
    internal static void SettingsChanged() => StreamingShell.Client.FuseLibrary(
        IsOn, PictureFolders.Here.For(PictureFolders.Here.Albums, PlayerSettingsStore.Instance.CacheAlbumArt));

    private static bool IsOn => PlayerSettingsStore.Instance.StreamingEnabled;

    /// <summary>True while the library has a service's songs, and so its playlists, in it.</summary>
    internal static bool HasService => IsOn && StreamingSessionStore.First is not null;

    private static void OnLibraryChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref version);
        dispatcher?.Enqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    private static void OnStatusChanged(object? sender, EventArgs e) =>
        dispatcher?.Enqueue(TakeStatus);

    private static void TakeStatus()
    {
        var now = StreamingShell.Client.LibraryStatus;
        if (now is { IsReading: true, Provider: not null })
        {
            // A new read starts from nothing.
            if (counted is null || now.SongCount < countTo) (counted, countFrom, countTo) = (now with { SongCount = 0 }, 0, 0);
            if (now.SongCount > countTo)
            {
                var took = countTo == 0 ? TimeSpan.FromSeconds(1) : Stopwatch.GetElapsedTime(countStarted);
                StartCount(now.SongCount, TimeSpan.FromTicks(Math.Clamp(took.Ticks, ShortestCount.Ticks, LongestCount.Ticks)));
            }
            counted = now with { SongCount = counted.SongCount };
        }
        else if (counted is { Total: > 0 } last && !now.ReadFailed && now.Provider is not null)
        {
            // The last songs are counted before it says that it is done.
            StartCount(last.Total, ShortestCount);
        }
        else
        {
            counter?.Stop();
            counted = null;
        }
        StatusChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void StartCount(int to, TimeSpan takes)
    {
        (countFrom, countTo, countTakes, countStarted) = (counted?.SongCount ?? 0, to, takes, Stopwatch.GetTimestamp());
        counter?.Start();
    }

    private static void CountOn()
    {
        if (counted is not { } last)
        {
            counter?.Stop();
            return;
        }
        var share = Math.Min(1, Stopwatch.GetElapsedTime(countStarted) / countTakes);
        counted = last with { SongCount = countFrom + (int)((countTo - countFrom) * share) };
        if (share >= 1)
        {
            counter?.Stop();
            if (!StreamingShell.Client.LibraryStatus.IsReading) counted = null;
        }
        StatusChanged?.Invoke(null, EventArgs.Empty);
    }
}
