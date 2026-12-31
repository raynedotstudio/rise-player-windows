using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>What the queue's songs can be sorted by.</summary>
public enum QueueSort { Title, Artist, Album, Length }

// The queue panel: which songs it lists, and the commands that rearrange them. Every command is a new playback order
// (QueueEdits), so each works the same with shuffle on, and each can be undone.
public sealed partial class PlayerViewModel
{
    // Above this many changed rows the list is refilled at once instead of row by row.
    private const int RowChangeLimit = 120;

    // Songs Smart queue put in the queue, which the list marks.
    private readonly HashSet<string> suggestedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The rows the queue panel lists: one tab's songs that match the search.</summary>
    public ObservableCollection<QueueItem> ShownQueueItems { get; } = new();

    [ObservableProperty] public partial QueueItem? CurrentQueueItem { get; set; }

    partial void OnCurrentQueueItemChanged(QueueItem? value) => PlayingSong.Set(value, IsPlaying);

    // Nothing is asked how far it is once there is no media, so what was shown last would stay.
    partial void OnHasMediaChanged(bool value)
    {
        if (value) return;
        IsPlaying = false;
        PlayPauseText = Strings.Get("Vm_Play.Text");
        CanSeek = false;
    }

    partial void OnIsPlayingChanged(bool value)
    {
        PlayingSong.Set(CurrentQueueItem, value);
        FollowPlaying(value);
    }

    [ObservableProperty] public partial QueueTab QueueTab { get; set; }

    [ObservableProperty] public partial string QueueFilter { get; set; } = "";

    /// <summary>How much is still to play: "12 songs up next · 48 min".</summary>
    [ObservableProperty] public partial string QueueSummary { get; set; } = "";

    /// <summary>What the last change to the queue did, while it can be undone.</summary>
    [ObservableProperty] public partial string QueueUndoText { get; set; } = "";

    /// <summary>Ends playback when the song playing finishes. Turns itself off once it has.</summary>
    [ObservableProperty] public partial bool StopAfterCurrent { get; set; }

    partial void OnQueueTabChanged(QueueTab value) => RefreshShownQueueItems();

    partial void OnQueueFilterChanged(string value) => RefreshShownQueueItems();

    // The next song is prepared ahead for a gapless change, which must not happen now, or must again.
    partial void OnStopAfterCurrentChanged(bool value) => UpdateNextPath();

    /// <summary>Whether rows can be dragged: only what is still to play, and only when all of it is listed.</summary>
    public bool CanReorderQueue => QueueTab == QueueTab.UpNext && string.IsNullOrWhiteSpace(QueueFilter);

    public int UpNextCount { get; private set; }
    public int PlayedCount { get; private set; }

    /// <summary>How many other songs in the queue, played or not, are from the album that is playing.</summary>
    [ObservableProperty] public partial int AlbumCount { get; set; }

    public bool CanUndoQueue => queue.CanUndo;

    /// <summary>Adds similar songs when the queue runs out. The same setting as on the Playback page.</summary>
    public bool SmartQueueEnabled
    {
        get => PlayerSettingsStore.Instance.SmartQueue;
        set
        {
            if (value == SmartQueueEnabled) return;
            PlayerSettingsStore.Instance.SmartQueue = value;
            OnPropertyChanged();
            if (value) ExtendQueueIfRunningOut();
        }
    }

    // Sorts the rows into played, playing and up next, after any change to the queue or to what is playing.
    private void RefreshQueueSections()
    {
        var at = QueueItems.FindIndex(item => item.IsCurrent);
        CurrentQueueItem = at < 0 ? null : QueueItems[at];
        PlayedCount = Math.Max(0, at);
        UpNextCount = QueueItems.Count - at - 1;
        OnPropertyChanged(nameof(PlayedCount));
        OnPropertyChanged(nameof(UpNextCount));
        AlbumCount = AlbumQueueItems().Length;
        RefreshShownQueueItems();
        RefreshQueueSummary();
        if (!CanUndoQueue) QueueUndoText = "";
    }

    // In the order they were added, which for an album is its own, even while the queue is shuffled.
    private QueueItem[] AlbumQueueItems()
    {
        if (CurrentQueueItem is not { } playing || string.IsNullOrWhiteSpace(playing.Album)) return [];
        var byPosition = QueueItems.ToDictionary(item => item.Index);
        var songs = QueueItems.Select(item => new AlbumSong(item.Index, item.Path, item.Album, item.Artist));
        return Array.ConvertAll(QueueEdits.RestOfAlbum(songs, playing.Index), position => byPosition[position]);
    }

    // Songs join the album list, and the matches of a search, once their tags are read.
    private void RefreshQueueAfterTags()
    {
        RefreshQueueSummary();
        AlbumCount = AlbumQueueItems().Length;
        if (QueueTab == QueueTab.Album || QueueFilter.Length > 0) RefreshShownQueueItems();
    }

    private void RefreshShownQueueItems()
    {
        IEnumerable<QueueItem> rows = QueueTab switch
        {
            // The last song played is the one most likely looked for, so this reads backwards.
            QueueTab.History => QueueItems.Take(PlayedCount).Reverse(),
            QueueTab.Album => AlbumQueueItems(),
            _ => QueueItems.Skip(QueueItems.Count - UpNextCount),
        };
        var words = QueueFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length > 0) rows = rows.Where(item => words.All(item.Mentions));
        Show(rows.ToList());
        OnPropertyChanged(nameof(CanReorderQueue));
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    // Changes only the rows that differ, so the list keeps its place and moves the rest.
    private void Show(List<QueueItem> rows)
    {
        var start = 0;
        while (start < rows.Count && start < ShownQueueItems.Count && ReferenceEquals(rows[start], ShownQueueItems[start])) start++;
        var end = 0;
        while (end < rows.Count - start && end < ShownQueueItems.Count - start && ReferenceEquals(rows[^(end + 1)], ShownQueueItems[^(end + 1)])) end++;

        var removed = ShownQueueItems.Count - start - end;
        var added = rows.Count - start - end;
        if (removed + added > RowChangeLimit)
        {
            ShownQueueItems.Clear();
            foreach (var row in rows) ShownQueueItems.Add(row);
            return;
        }
        for (var i = 0; i < removed; i++) ShownQueueItems.RemoveAt(start);
        for (var i = 0; i < added; i++) ShownQueueItems.Insert(start + i, rows[start + i]);
    }

    private void RefreshQueueSummary()
    {
        if (!HasMedia || UpNextCount == 0)
        {
            QueueSummary = HasMedia ? Strings.Get("Queue_NothingNext") : "";
            return;
        }
        var upNext = QueueItems.Skip(QueueItems.Count - UpNextCount).ToList();
        var songs = UpNextCount == 1 ? Strings.Get("Queue_OneNext") : Strings.Format("Queue_CountNext", UpNextCount);
        // A total that leaves songs out would mislead, so it shows once every length is known.
        QueueSummary = upNext.All(item => item.Duration > TimeSpan.Zero)
            ? $"{songs} \u00B7 {LibraryHubRules.RuntimeLabel(TimeSpan.FromTicks(upNext.Sum(item => item.Duration.Ticks)))}"
            : songs;
    }

    public void PlayQueueItemsNext(IReadOnlyCollection<QueueItem> items) =>
        ArrangeQueue(QueueEdits.PlayNext(QueueOrder(), queue.Index, Positions(items)), Strings.Get("Queue_Done_Moved"));

    public void PlayQueueItemsLast(IReadOnlyCollection<QueueItem> items) =>
        ArrangeQueue(QueueEdits.PlayLast(QueueOrder(), queue.Index, Positions(items)), Strings.Get("Queue_Done_Moved"));

    /// <summary>Puts dragged rows before <paramref name="before"/>, or last when it is null.</summary>
    public void MoveQueueItems(IReadOnlyCollection<QueueItem> items, QueueItem? before) =>
        ArrangeQueue(QueueEdits.MoveBefore(QueueOrder(), queue.Index, Positions(items), before?.Index), Strings.Get("Queue_Done_Moved"));

    [RelayCommand]
    private void MoveQueueItemUp(QueueItem? item) => NudgeQueueItem(item, -1);

    [RelayCommand]
    private void MoveQueueItemDown(QueueItem? item) => NudgeQueueItem(item, 1);

    private void NudgeQueueItem(QueueItem? item, int offset)
    {
        if (item is not null && IsQueued(item))
            ArrangeQueue(QueueEdits.Nudge(QueueOrder(), queue.Index, item.Index, offset), Strings.Get("Queue_Done_Moved"));
    }

    [RelayCommand]
    private void ClearUpNext() => ArrangeQueue(QueueEdits.ClearUpNext(QueueOrder(), queue.Index), Strings.Get("Queue_Done_ClearedNext"));

    [RelayCommand]
    private void ClearPlayed() => ArrangeQueue(QueueEdits.ClearPlayed(QueueOrder(), queue.Index), Strings.Get("Queue_Done_ClearedPlayed"));

    [RelayCommand]
    private void RemoveQueueDuplicates()
    {
        var songs = QueueItems.ToDictionary(item => item.Index, item => new PlaylistSong(item.Path, item.Title, item.Artist));
        var before = queue.Count;
        ArrangeQueue(QueueEdits.RemoveDuplicates(QueueOrder(), queue.Index, i => songs.GetValueOrDefault(i) ?? new PlaylistSong(queue.Files[i])),
            () => RemovedText(before - queue.Count));
        if (queue.Count == before) ShowStatusNotice(Strings.Get("Queue_NoDuplicates"));
    }

    public void SortUpNext(QueueSort by)
    {
        var rows = QueueItems.ToDictionary(item => item.Index);
        var order = QueueOrder();
        ArrangeQueue(by switch
        {
            QueueSort.Artist => QueueEdits.SortUpNext(order, queue.Index, i => rows[i].Artist),
            QueueSort.Album => QueueEdits.SortUpNext(order, queue.Index, i => rows[i].Album),
            QueueSort.Length => QueueEdits.SortUpNext(order, queue.Index, i => rows[i].Duration),
            _ => QueueEdits.SortUpNext(order, queue.Index, i => rows[i].Title),
        }, Strings.Get("Queue_Done_Sorted"));
    }

    [RelayCommand]
    private void ReverseUpNext() => ArrangeQueue(QueueEdits.ReverseUpNext(QueueOrder(), queue.Index), Strings.Get("Queue_Done_Sorted"));

    [RelayCommand]
    private void MixUpNext() => ArrangeQueue(QueueEdits.MixUpNext(QueueOrder(), queue.Index, Random.Shared), Strings.Get("Queue_Done_Sorted"));

    [RelayCommand]
    private Task RemoveQueueItemAsync(QueueItem? item) => item is null ? Task.CompletedTask : RemoveQueueItemsAsync(new[] { item });

    /// <summary>Removes rows. When the song playing is one of them, the next that stays starts.</summary>
    public async Task RemoveQueueItemsAsync(IReadOnlyCollection<QueueItem> items)
    {
        var picked = Positions(items).ToHashSet();
        if (disposed || picked.Count == 0) return;
        // Another song is about to start, and only one can at a time.
        if (picked.Contains(queue.Index) && IsBusy) return;
        var removal = queue.Remove(picked, IsShuffling);
        if (removal == QueueRemoval.Everything)
        {
            await CloseMediaAsync();
            return;
        }
        if (removal == QueueRemoval.Nothing) return;
        FinishQueueEdit(RemovedText(picked.Count));
        if (removal == QueueRemoval.CurrentRemoved) await OpenCurrentAsync();
    }

    [RelayCommand]
    private void UndoQueue()
    {
        if (disposed || queue.Undo(IsShuffling) is not { } shuffling) return;
        IsShuffling = shuffling;
        QueueUndoText = "";
        ShowQueueEdit();
    }

    /// <summary>Saves the queue, in the order it plays, as a playlist, but for songs of a disc.</summary>
    public async Task SaveQueueAsPlaylistAsync(NewPlaylist playlist)
    {
        var songs = SavableQueueItems().Select(item => streaming.Find(item.Path) is { } details
            ? EntrySongs.From(item.Path, details)
            : new PlaylistSong(item.Path, item.Title, item.Artist, item.Album)).ToArray();
        if (songs.Length == 0 || await CreatePlaylistAsync(playlist, songs) is null) return;
        var left = queue.Count - songs.Length;
        ShowStatusNotice(left == 0 ? Strings.Format("Queue_Saved", playlist.Name) : Strings.Format("Queue_SavedSome", playlist.Name, left));
    }

    public bool CanSaveQueue => SavableQueueItems().Any();

    private IEnumerable<QueueItem> SavableQueueItems() => QueueOrder().Select(i => QueueItems[i]).Where(item => EntrySongs.CanKeep([item.Path]));

    // Joins songs to the queue without disturbing the order of those already in it, shuffled or not.
    private void AddToQueue(IReadOnlyList<string> paths, bool playNext)
    {
        queue.Add(paths, playNext, IsShuffling);
        ShowQueueEdit();
    }

    /// <summary>Adds files dropped on the queue, or picked for it.</summary>
    public void AddFilesToQueue(IEnumerable<string> paths)
    {
        var valid = paths.Where(MediaSource.IsSupported).ToArray();
        if (disposed || valid.Length == 0) return;
        if (!HasMedia)
        {
            Run(() => OpenAsync(valid));
            return;
        }
        AddToQueue(valid, playNext: false);
        StatusMessage = Strings.Format("Vm_Added_To_Queue.Text", valid.Length);
    }

    private void ArrangeQueue(int[] order, string done) => ArrangeQueue(order, () => done);

    private void ArrangeQueue(int[] order, Func<string> done)
    {
        if (!disposed && queue.Count > 0 && queue.Edit(order, IsShuffling)) FinishQueueEdit(done());
    }

    private void FinishQueueEdit(string done)
    {
        ShowQueueEdit();
        // Cleared first, so the same change made twice is announced twice.
        QueueUndoText = "";
        QueueUndoText = done;
    }

    private void ShowQueueEdit()
    {
        if (!queue.HasMultiple)
        {
            queue.ResetShuffle();
            IsShuffling = false;
        }
        RebuildQueueItems();
        NotifyNavigation();
        UpdateNextPath();
    }

    private int[] QueueOrder() => queue.PlaybackOrder(IsShuffling).ToArray();

    // A row can outlive its place in the queue, such as in a menu left open while the queue changed.
    private bool IsQueued(QueueItem item) => item.Index >= 0 && item.Index < queue.Count && queue.Files[item.Index] == item.Path;

    private IEnumerable<int> Positions(IEnumerable<QueueItem> items) => items.Where(IsQueued).Select(item => item.Index);

    private static string RemovedText(int count) => count == 1 ? Strings.Get("Queue_Done_RemovedOne") : Strings.Format("Queue_Done_Removed", count);
}
