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
        NameQueue();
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
        NameQueue();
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
        SongDetails song;
        byte[]? artwork;
        if (AudioCdRegistry.TryGetTrack(path, out var cd))
        {
            song = new SongDetails(cd.Title, cd.Artist, cd.Album, cd.Duration, null, null);
            artwork = cd.Artwork;
        }
        else
        {
            song = StreamingShell.Client.Song(path);
            artwork = StreamingShell.Client.CoverOf(song);
        }
        needsTags = song.NeedsReading;
        var title = song.Title;
        if (isCurrent && PlayingTitleOf(path) is { } playing) title = playing;
        return new QueueItem(index, path, title, song.Artist, song.Album, artwork, isCurrent)
        {
            Duration = song.Duration,
            CoverAddress = AddressOf(song.ArtworkUrl),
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
        List<(QueueItem Item, SongDetails Tags, byte[]? Cover)> loaded;
        try
        {
            loaded = await Task.Run(() =>
            {
                var results = new List<(QueueItem, SongDetails, byte[]?)>(pending.Count);
                foreach (var entry in pending)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    var tags = StreamingShell.Client.ReadSong(entry.Path);
                    results.Add((entry.Item, tags, StreamingShell.Client.CoverOf(tags)));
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
            foreach (var (item, tags, cover) in loaded)
            {
                if (!listed.Contains(item)) continue;
                var title = (item.IsCurrent ? PlayingTitleOf(item.Path) : null) ?? tags.Title;
                item.UpdateMetadata(title, tags.Artist, tags.Album, cover);
                if (item.Duration == TimeSpan.Zero) item.Duration = tags.Duration;
            }
            RefreshQueueAfterTags();
        });
    }

    private static Uri? AddressOf(string? artworkUrl) =>
        Uri.TryCreate(artworkUrl, UriKind.Absolute, out var address) ? address : null;
}
