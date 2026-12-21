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
        for (var i = 0; i < QueueItems.Count; i++)
            QueueItems[i].IsCurrent = i == queue.Index;
        RebuildQueueAlbumItems();
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildQueueAlbumItems()
    {
        QueueAlbumItems.Clear();
        var album = HasMedia && Properties != null ? Properties.Album : null;
        if (!string.IsNullOrWhiteSpace(album))
            foreach (var item in QueueItems)
                if (string.Equals(item.Album, album, StringComparison.OrdinalIgnoreCase))
                    QueueAlbumItems.Add(item);
        OnPropertyChanged(nameof(QueueItemsSource));
        OnPropertyChanged(nameof(QueueEmptyVisible));
        OnPropertyChanged(nameof(QueueEmptyVisibility));
    }

    private void RebuildQueueItems()
    {
        CancelQueueTagLoading();
        QueueItems.Clear();
        var pendingTags = new List<(QueueItem Item, string Path)>();
        foreach (var i in queue.PlaybackOrder(IsShuffling))
        {
            var path = queue.Files[i];
            var item = CreateQueueItem(i, path, i == queue.Index, out var needsTags);
            QueueItems.Add(item);
            if (needsTags) pendingTags.Add((item, path));
        }
        RebuildQueueAlbumItems();
        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (pendingTags.Count > 0)
        {
            queueTagsCts = new CancellationTokenSource();
            _ = LoadQueueTagsAsync(pendingTags, queueTagsCts.Token);
        }
    }

    private QueueItem CreateQueueItem(int index, string path, bool isCurrent, out bool needsTags)
    {
        string title;
        string artist;
        string album;
        byte[]? artwork = null;
        needsTags = false;

        if (streaming.TryGet(path, out var remote))
        {
            title = remote.Title;
            artist = remote.Artist;
            album = remote.Album;
            artwork = streaming.GetCachedArtwork(path);
            // Ask for missing artwork once per track; repeated queue rebuilds use the cached result.
            if (artwork is null && remote.ArtworkUrl is not null && remoteArtworkRequested.Add(path))
                _ = LoadRemoteArtworkAsync(path);
        }
        else if (AudioCdRegistry.TryGetTrack(path, out var cd))
        {
            title = cd.Title;
            artist = cd.Artist;
            album = cd.Album;
            artwork = cd.Artwork;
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
        }
        else
        {
            title = MediaSource.DisplayName(path);
            artist = "";
            album = "";
            needsTags = true;
        }

        if (isCurrent && HasMedia && Properties != null && !string.IsNullOrWhiteSpace(Properties.Title))
            title = Properties.Title;
        return new QueueItem(index, path, title, artist, album, artwork, isCurrent);
    }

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
            foreach (var (item, _, tags) in loaded)
            {
                if (!QueueItems.Contains(item)) continue;
                var title = item.IsCurrent && HasMedia && Properties != null && !string.IsNullOrWhiteSpace(Properties.Title)
                    ? Properties.Title
                    : tags.Title;
                item.UpdateMetadata(title, tags.Artist, tags.Album, tags.Artwork);
            }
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
            foreach (var item in QueueItems.Where(item => item.Path == path))
                item.Artwork = artwork;
        });
    }

}
