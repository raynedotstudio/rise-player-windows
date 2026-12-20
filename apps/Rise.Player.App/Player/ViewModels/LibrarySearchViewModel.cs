using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player.ViewModels;

// State for the media search page: the query, filter, sort and view choices, and the grouped results.
// The library is read into a snapshot when it changes, so typing only filters that snapshot.
internal sealed partial class LibrarySearchViewModel : ObservableObject, IDisposable
{
    private const int DebounceMilliseconds = 250;

    private readonly IContentHubHost host;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly DispatcherQueueTimer suggestTimer;
    private IReadOnlyDictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>> entries = new Dictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>>();
    private IReadOnlyList<IndexedMediaItem> visibleItems = Array.Empty<IndexedMediaItem>();

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial LibrarySearchFilter Filter { get; set; } = LibrarySearchFilter.All;

    [ObservableProperty]
    public partial LibrarySortField SortField { get; set; } = LibrarySortField.Title;

    [ObservableProperty]
    public partial bool Descending { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<LibrarySearchSection> Sections { get; set; } = Array.Empty<LibrarySearchSection>();

    [ObservableProperty]
    public partial bool HasResults { get; set; }

    [ObservableProperty]
    public partial IReadOnlySet<LibrarySearchFilter> AvailableFilters { get; set; } = new HashSet<LibrarySearchFilter>();

    [ObservableProperty]
    public partial IReadOnlyList<LibrarySearchSuggestion> Suggestions { get; set; } = Array.Empty<LibrarySearchSuggestion>();

    public LibrarySearchViewModel(IContentHubHost host)
    {
        this.host = host;
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        searchTimer = dispatcher.CreateTimer();
        searchTimer.Interval = TimeSpan.FromMilliseconds(DebounceMilliseconds);
        searchTimer.IsRepeating = false;
        searchTimer.Tick += (_, _) => ApplySearch();

        suggestTimer = dispatcher.CreateTimer();
        suggestTimer.Interval = TimeSpan.FromMilliseconds(DebounceMilliseconds);
        suggestTimer.IsRepeating = false;
        suggestTimer.Tick += (_, _) => ApplySuggestions();

        host.LibraryIndexer.IndexChanged += OnLibraryChanged;
        LibraryHiddenStore.Changed += OnLibraryChanged;
        RebuildSnapshot();
    }

    partial void OnQueryChanged(string value) => RestartTimers();

    partial void OnFilterChanged(LibrarySearchFilter value) => RestartSearch();

    partial void OnSortFieldChanged(LibrarySortField value) => RestartSearch();

    partial void OnDescendingChanged(bool value) => RestartSearch();

    // Results and suggestions wait for typing to pause, so each keystroke does not run a search.
    private void RestartTimers()
    {
        RestartSearch();
        suggestTimer.Stop();
        suggestTimer.Start();
    }

    private void RestartSearch()
    {
        searchTimer.Stop();
        searchTimer.Start();
    }

    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        RebuildSnapshot();
        ApplySearch();
        ApplySuggestions();
    }

    // Reads the library once per change, not per keystroke.
    private void RebuildSnapshot()
    {
        var hidden = LibraryHiddenStore.Paths;
        visibleItems = host.LibraryIndexer.Items.Where(i => !hidden.Contains(i.Path)).ToList();
        entries = LibrarySearch.BuildEntries(visibleItems, hidden);
    }

    private void ApplySuggestions()
    {
        Suggestions = LibrarySearch.Suggest(visibleItems, Query);
    }

    private void ApplySearch()
    {
        Sections = LibrarySearch.Search(entries, Query, Filter, SortField, Descending);
        HasResults = Sections.Count > 0;
        AvailableFilters = LibrarySearch.AvailableFilters(entries, Query);
    }

    // Runs the search at once, without waiting for the debounce. Used when the page opens with a query.
    public void SearchNow()
    {
        searchTimer.Stop();
        suggestTimer.Stop();
        ApplySuggestions();
        ApplySearch();
    }

    public void Dispose()
    {
        searchTimer.Stop();
        suggestTimer.Stop();
        host.LibraryIndexer.IndexChanged -= OnLibraryChanged;
        LibraryHiddenStore.Changed -= OnLibraryChanged;
    }
}
