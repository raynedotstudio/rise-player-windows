using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;
using Windows.Networking.Connectivity;

namespace Rise.App.Player;

// Smart queue: when the last song in the queue starts, similar songs join the end so the music never stops. A signed-in
// streaming service recommends them when the PC is online; otherwise they come from the user's own library.
public sealed partial class PlayerViewModel
{
    private const int SmartQueueBatch = 5;
    private Task? smartQueueTask;
    // Songs Smart queue has added this session, so it never offers the same song twice.
    private readonly HashSet<string> smartQueueAdded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds similar songs to the end of the queue when Smart queue is on and the last song is playing.</summary>
    internal void ExtendQueueIfRunningOut()
    {
        if (disposed || queue.Count == 0 || !PlayerSettingsStore.Instance.SmartQueue) return;
        // Repeat keeps the music going by itself; a collection still joining the queue will add songs anyway.
        if (RepeatMode != RepeatMode.Off || queue.NextIndex(repeatAll: false, IsShuffling) >= 0) return;
        if (smartQueueTask is { IsCompleted: false } || collectionResolutionCts is not null || Properties is { IsVideo: true }) return;
        smartQueueTask = ExtendQueueAsync(queue.Current, queue.Count);
    }

    private async Task ExtendQueueAsync(string seedPath, int queueCount)
    {
        try
        {
            var catalogSource = libraryCatalog ??= new LibraryCatalog(LibraryIndexer);
            var exclude = SmartQueueExclusions();
            var seed = await Task.Run(() => SeedTraits(seedPath, catalogSource.Current));
            var paths = await SuggestSmartQueueAsync(seed, exclude, catalogSource);
            // The queue may have changed while songs were found; they are added only to the queue they were found for.
            if (disposed || paths.Count == 0 || queue.Count != queueCount ||
                !string.Equals(queue.Current, seedPath, StringComparison.OrdinalIgnoreCase)) return;
            AppendSmartQueueSongs(paths);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Smart queue is a nicety; a failure leaves the queue as it was.
            Debug.WriteLine(ex);
            AppLog.Append("streaming.log", $"Smart queue failed: {ex.Message}");
        }
    }

    private async Task<IReadOnlyList<string>> SuggestSmartQueueAsync(SongTraits seed, HashSet<string> exclude, LibraryCatalog catalogSource)
    {
        if (PlayerSettingsStore.Instance.StreamingEnabled && HasInternet())
        {
            var tracks = await SmartQueueRecommender.RecommendAsync(seed, exclude, SmartQueueBatch, CancellationToken.None);
            var resolved = await Task.WhenAll(tracks.Select(async track => (Track: track, Path: await ResolvePlayableSafeAsync(track, CancellationToken.None))));
            var paths = new List<string>();
            foreach (var (track, path) in resolved)
            {
                if (path is null || exclude.Contains(path) || paths.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                RegisterResolvedTrack(track, path);
                smartQueueAdded.Add(SmartQueueRecommender.Traits(track).SongKey);
                paths.Add(path);
            }
            if (paths.Count > 0) return paths;
        }

        // Offline, signed out, or nothing recommended: alike songs from the library.
        var picks = await Task.Run(() =>
        {
            var library = catalogSource.Current?.Entries(LibraryHubKind.Songs)
                .Where(entry => !entry.IsVideo && entry.Paths.Length > 0)
                .Select(Traits) ?? [];
            return SmartQueuePicker.Pick(seed, library, exclude, SmartQueueBatch, Random.Shared);
        });
        foreach (var pick in picks) smartQueueAdded.Add(pick.SongKey);
        return picks.Select(pick => pick.Path).ToArray();
    }

    // Every song already queued (by path, and by title and artist, so another source's copy is not added either),
    // and every song Smart queue has added before.
    private HashSet<string> SmartQueueExclusions()
    {
        var exclude = new HashSet<string>(smartQueueAdded, StringComparer.OrdinalIgnoreCase);
        foreach (var path in queue.Files) exclude.Add(path);
        foreach (var item in QueueItems) exclude.Add(new SongTraits(item.Path, item.Title, item.Artist).SongKey);
        return exclude;
    }

    // What is known about the song playing: its library tags (genre and year too) for a local file, otherwise the
    // details it was queued with.
    private SongTraits SeedTraits(string path, RiseHubCatalog? catalog)
    {
        if (!MediaSource.IsOnline(path) && catalog?.RowsForPaths(new[] { path }).FirstOrDefault() is { } row)
            return Traits(row) with { Path = path };
        if (streaming.TryGet(path, out var remote))
            return new SongTraits(path, remote.Title, remote.Artist, remote.Album);
        var properties = Properties;
        return new SongTraits(path, properties?.Title ?? "", properties?.Artist ?? "", properties?.Album ?? "");
    }

    private static SongTraits Traits(HubEntry entry) => new(
        entry.Paths[0],
        string.IsNullOrWhiteSpace(entry.Title) ? System.IO.Path.GetFileNameWithoutExtension(entry.FileName) : entry.Title,
        entry.Artist,
        entry.Album,
        entry.Genre,
        entry.Year);

    private void AppendSmartQueueSongs(IReadOnlyList<string> paths)
    {
        var first = queue.Count;
        queue.Append(paths);
        if (IsShuffling)
        {
            // The new songs join the shuffle after the song playing.
            ApplyQueueReplacement();
        }
        else
        {
            var pendingTags = new List<(QueueItem Item, string Path)>();
            for (var i = 0; i < paths.Count; i++)
            {
                var item = CreateQueueItem(first + i, paths[i], isCurrent: false, out var needsTags);
                QueueItems.Add(item);
                if (needsTags) pendingTags.Add((item, paths[i]));
            }
            RebuildQueueAlbumItems();
            QueueChanged?.Invoke(this, EventArgs.Empty);
            if (pendingTags.Count > 0) _ = LoadQueueTagsAsync(pendingTags);
        }
        NotifyNavigation();
        UpdateNextPath();
        ShowStatusNotice(Strings.Format("Vm_SmartQueue_Added.Text", paths.Count), "\uE8B1");
    }

    private static bool HasInternet()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch (COMException)
        {
            return false;
        }
    }
}
