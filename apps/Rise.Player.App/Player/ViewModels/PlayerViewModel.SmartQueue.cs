using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

// Smart queue: when the last song in the queue starts, similar songs join the end so the music never stops. A signed-in
// streaming service recommends them when the PC is online; otherwise they come from the user's own library.
public sealed partial class PlayerViewModel
{
    /// <summary>Adds similar songs to the end of the queue when Smart queue is on and the last song is playing.</summary>
    internal void ExtendQueueIfRunningOut()
    {
        if (disposed || !PlayerSettingsStore.Instance.SmartQueue) return;
        if (queue.BeginExtending(RepeatMode, IsShuffling, Properties is { IsVideo: true })) _ = ExtendQueueAsync();
    }

    private async Task ExtendQueueAsync()
    {
        var paths = await FindMoreSongsAsync();
        // The queue may have changed while songs were found; they are added only to the queue they were found for.
        if (!disposed && queue.EndExtending() && paths.Length > 0) AppendSmartQueueSongs(paths);
    }

    private async Task<string[]> FindMoreSongsAsync()
    {
        try
        {
            var library = libraryCatalog ??= new LibraryCatalog(LibraryIndexer);
            var playing = new NamedSong(queue.Current, Properties?.Title ?? "", Properties?.Artist ?? "");
            var queued = QueueItems.Select(item => new NamedSong(item.Path, item.Title ?? "", item.Artist ?? "")).ToArray();
            var (catalog, taste) = await Task.Run(async () => (library.Current, await SuggestionStore.TasteAsync(library.Current)));
            var isOnline = PlayerSettingsStore.Instance.StreamingEnabled && RiseNetwork.IsOnline;
            return await StreamingShell.Client.MoreSongsAsync(catalog, playing, queued, taste, isOnline);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Smart queue is a nicety; a failure leaves the queue as it was.
            Debug.WriteLine(ex);
            AppLog.Append("streaming.log", $"Smart queue failed: {ex.Message}");
            return [];
        }
    }

    private void AppendSmartQueueSongs(IReadOnlyList<string> paths)
    {
        foreach (var path in paths) suggestedPaths.Add(path);
        AddToQueue(paths, playNext: false);
        ShowStatusNotice(Strings.Format("Vm_SmartQueue_Added.Text", paths.Count), "\uE8B1");
    }
}
