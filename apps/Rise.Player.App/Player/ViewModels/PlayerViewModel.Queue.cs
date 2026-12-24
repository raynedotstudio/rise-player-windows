using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class PlayerViewModel
{
    private readonly HashSet<string> remoteArtworkRequested = new(StringComparer.Ordinal);
    private CancellationTokenSource? queueTagsCts;

    private void CancelQueueTagLoading()
    {
        queueTagsCts?.Cancel();
        queueTagsCts?.Dispose();
        queueTagsCts = null;
    }

    private void SyncCurrentQueueItem()
    {
        if (QueueItems.Count != queue.Count)
        {
            RebuildQueueItems();
            return;
        }
        foreach (var item in QueueItems) item.IsCurrent = item.Index == queue.Index;
        RefreshQueueSections();
    }

    private void RebuildQueueItems()
    {
        CancelQueueTagLoading();
        // A song keeps its row, so the list can move it instead of drawing it again.
        var rows = QueueItems.GroupBy(item => item.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<QueueItem>(g), StringComparer.Ordinal);
        QueueItems.Clear();
        var pendingTags = new List<(QueueItem Item, string Path)>();
        foreach (var i in queue.PlaybackOrder(IsShuffling))
        {
            var path = queue.Files[i];
            var item = CreateQueueItem(i, path, i == queue.Index, out var needsTags);
            if (rows.TryGetValue(path, out var known) && known.TryDequeue(out var row))
            {
                row.Take(item, keepDetails: needsTags);
                item = row;
            }
            QueueItems.Add(item);
            if (needsTags) pendingTags.Add((item, path));
        }
        RefreshQueueSections();
        LoadQueueDetails(pendingTags);
    }

    // Adds rows for songs that have just joined the end of a queue that is not shuffled.
    private void AppendQueueItems(int first)
    {
        var pendingTags = new List<(QueueItem Item, string Path)>();
        for (var i = first; i < queue.Count; i++)
        {
            var item = CreateQueueItem(i, queue.Files[i], isCurrent: false, out var needsTags);
            QueueItems.Add(item);
            if (needsTags) pendingTags.Add((item, item.Path));
        }
        RefreshQueueSections();
        LoadQueueDetails(pendingTags);
    }

    private void LoadQueueDetails(IReadOnlyList<(QueueItem Item, string Path)> pendingTags)
    {
        queueTagsCts ??= new CancellationTokenSource();
        if (pendingTags.Count > 0) _ = LoadQueueTagsAsync(pendingTags, queueTagsCts.Token);
        _ = LoadQueueLengthsAsync(queueTagsCts.Token);
    }

    // The library knows the lengths of streamed songs, which carry no tags to read them from.
    private async Task LoadQueueLengthsAsync(CancellationToken cancellationToken)
    {
        var missing = QueueItems.Where(item => item.Duration == TimeSpan.Zero).Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length == 0) return;
        var source = libraryCatalog ??= new LibraryCatalog(LibraryIndexer);
        Dictionary<string, TimeSpan> lengths;
        try
        {
            lengths = await Task.Run(() => (source.Current?.RowsForPaths(missing) ?? [])
                .Where(row => row.DurationMs > 0 && row.Paths.Length > 0)
                .GroupBy(row => row.Paths[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => TimeSpan.FromMilliseconds(g.First().DurationMs), StringComparer.OrdinalIgnoreCase), cancellationToken);
        }
        catch (OperationCanceledException) { return; }
        if (lengths.Count == 0) return;
        dispatcher.Enqueue(() =>
        {
            if (disposed || cancellationToken.IsCancellationRequested) return;
            foreach (var item in QueueItems)
                if (lengths.TryGetValue(item.Path, out var length)) item.Duration = length;
            RefreshQueueSummary();
        });
    }

    private QueueItem CreateQueueItem(int index, string path, bool isCurrent, out bool needsTags)
    {
        string title;
        string artist;
        string album;
        byte[]? artwork = null;
        var duration = TimeSpan.Zero;
        needsTags = false;

        if (streaming.Find(path) is { } remote)
        {
            title = remote.Title;
            artist = remote.Artist;
            album = remote.Album;
            duration = remote.Duration;
            artwork = streaming.GetCachedArtwork(path);
            // Ask for missing artwork once at a time; repeated queue rebuilds use the cached result.
            if (artwork is null && remote.ArtworkUrl is not null && remoteArtworkRequested.Add(path))
                _ = LoadRemoteArtworkAsync(path);
        }
        else if (AudioCdRegistry.TryGetTrack(path, out var cd))
        {
            title = cd.Title;
            artist = cd.Artist;
            album = cd.Album;
            artwork = cd.Artwork;
            duration = cd.Duration;
        }
        else if (MediaSource.IsOnline(path) || MediaSource.IsDisc(path))
        {
            title = MediaSource.DisplayName(path);
            artist = "";
            album = "";
        }
        else if (MediaTagReader.TryGetCached(path, out var tags))
        {
            title = tags.Title;
            artist = tags.Artist;
            album = tags.Album;
            artwork = tags.Artwork;
            duration = tags.Duration;
        }
        else
        {
            title = MediaSource.DisplayName(path);
            artist = "";
            album = "";
            needsTags = true;
        }

        if (isCurrent && PlayingTitleOf(path) is { } playing) title = playing;
        return new QueueItem(index, path, title, artist, album, artwork, isCurrent)
        {
            Duration = duration,
            IsSuggested = suggestedPaths.Contains(path),
        };
    }

    // The title the player read from the song itself. While a song is opening the player still has the last one's.
    private string? PlayingTitleOf(string path) =>
        HasMedia && Properties is { } playing && string.Equals(playing.Path, path, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(playing.Title)
            ? playing.Title
            : null;

    // Reads missing tags in parallel off the UI thread, then fills the matching rows on the UI thread.
    private async Task LoadQueueTagsAsync(IReadOnlyList<(QueueItem Item, string Path)> pending, CancellationToken cancellationToken = default)
    {
        List<(QueueItem Item, string Path, MediaTags Tags)> loaded;
        try
        {
            loaded = await Task.Run(() =>
            {
                var results = new List<(QueueItem, string, MediaTags)>(pending.Count);
                foreach (var entry in pending)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    results.Add((entry.Item, entry.Path, MediaTagReader.Read(entry.Path)));
                }
                return results;
            }, cancellationToken);
        }
        catch (OperationCanceledException) { return; }

        if (disposed || cancellationToken.IsCancellationRequested) return;
        dispatcher.Enqueue(() =>
        {
            if (disposed || cancellationToken.IsCancellationRequested) return;
            var listed = QueueItems.ToHashSet();
            foreach (var (item, _, tags) in loaded)
            {
                if (!listed.Contains(item)) continue;
                var title = (item.IsCurrent ? PlayingTitleOf(item.Path) : null) ?? tags.Title;
                item.UpdateMetadata(title, tags.Artist, tags.Album, tags.Artwork);
                if (item.Duration == TimeSpan.Zero) item.Duration = tags.Duration;
            }
            RefreshQueueAfterTags();
        });
    }

    // Remote tracks have no embedded art, so their artwork arrives after the rows are built and is applied to the matching row.
    private async Task LoadRemoteArtworkAsync(string path)
    {
        var artwork = await GetArtworkSafeAsync(path);
        if (disposed || artwork is null) return;
        dispatcher.Enqueue(() =>
        {
            if (disposed) return;
            // Only a picture that could not be had is not asked for again: this one may be let go of before the next rebuild.
            remoteArtworkRequested.Remove(path);
            foreach (var item in QueueItems.Where(item => item.Path == path))
                item.Artwork = artwork;
        });
    }

}
