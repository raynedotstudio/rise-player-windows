using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Putting a saved playlist's songs in another order, with the buttons on a row or by dragging it. The row moves at once
// and the playlist's file follows.
public sealed partial class CollectionDetailsPage
{
    private ObservableCollection<LibraryHubEntry> movableTracks = [];
    private LibraryHubEntry? draggedTrack;
    private int unsavedMoves;
    private Task savingMoves = Task.CompletedTask;

    private void LetTracksMove()
    {
        ItemList.CanDragItems = true;
        ItemList.CanReorderItems = true;
        ItemList.AllowDrop = true;
        ItemList.DragItemsStarting += (_, e) => draggedTrack = e.Items.FirstOrDefault() as LibraryHubEntry;
        ItemList.DragItemsCompleted += (_, _) => OnTrackDropped();
        DragScroll.Attach(ItemList, PageScroll);
    }

    private void ShowMovableTracks()
    {
        foreach (var track in tracks)
            track.MoveCommand = new RelayCommand<int>(places => MoveTrack(track, places), places => CanMoveTrack(track, places));
        movableTracks = new ObservableCollection<LibraryHubEntry>(tracks);
        ItemList.ItemsSource = movableTracks;
    }

    private bool CanMoveTrack(LibraryHubEntry track, int places)
    {
        var index = Array.IndexOf(tracks, track);
        return index >= 0 && index + places >= 0 && index + places < tracks.Length;
    }

    private void MoveTrack(LibraryHubEntry track, int places)
    {
        if (!CanMoveTrack(track, places)) return;
        var from = Array.IndexOf(tracks, track);
        movableTracks.Move(from, from + places);
        SaveMove(from, from + places);
    }

    // The list has already moved the row.
    private void OnTrackDropped()
    {
        if (draggedTrack is not { } track) return;
        draggedTrack = null;
        var from = Array.IndexOf(tracks, track);
        var to = movableTracks.IndexOf(track);
        if (from >= 0 && to >= 0 && from != to) SaveMove(from, to);
    }

    private void SaveMove(int from, int to)
    {
        tracks = [.. movableTracks];
        playPaths = Moved(playPaths, from, to);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ListViewExtensions.ApplyAlternatingToRealizedRows(ItemList));
        unsavedMoves++;
        savingMoves = SaveMoveAsync(savingMoves, from, to - from);
        viewModel.Run(() => savingMoves);
    }

    // One after the other, as each names a song by the place the one before left it in.
    private async Task SaveMoveAsync(Task earlier, int index, int places)
    {
        await earlier.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            await viewModel.MovePlaylistEntryAsync(Saved, index, places);
        }
        finally
        {
            unsavedMoves--;
        }
        if (unsavedMoves > 0 || !IsLoaded) return;
        // Its covers are those of the first songs.
        PlaylistCover.Refresh();
        await ReloadIfChangedAsync();
    }

    // Shows the playlist again when its file has other songs than the page, or a move could not be saved.
    private async Task ReloadIfChangedAsync()
    {
        if (unsavedMoves > 0) return;
        var paths = await viewModel.LoadPlaylistEntriesAsync(Saved);
        if (unsavedMoves == 0 && IsLoaded && !paths.SequenceEqual(playPaths)) Reload();
    }

    private static List<string> Moved(IReadOnlyList<string> paths, int from, int to)
    {
        var moved = paths.ToList();
        var path = moved[from];
        moved.RemoveAt(from);
        moved.Insert(to, path);
        return moved;
    }
}
