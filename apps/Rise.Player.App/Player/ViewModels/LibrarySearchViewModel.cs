using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player.ViewModels;

// State for the media search page: the query, filter and sort choices, and the grouped results.
// The library is searched in the Rust core, whose rows are built once per catalog, so its results show at once. The
// streaming service's whole catalogue is searched as well (CatalogSearchViewModel), and joins them when it answers.
internal sealed partial class LibrarySearchViewModel : ObservableObject, IDisposable
{
    private const int DebounceMilliseconds = 250;

    private static readonly SearchCategory[] CategoryOrder =
        [SearchCategory.Songs, SearchCategory.Albums, SearchCategory.Artists, SearchCategory.Videos, SearchCategory.Playlists];

    private readonly IContentHubHost host;
    private readonly DispatcherQueue dispatcher;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly CatalogSearchViewModel online;
    private RiseHubCatalog? catalog;
    private IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> entries = new Dictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>>();
    private readonly ConcurrentDictionary<string, string> extensionLyrics = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? lyricsIndexCts;

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SearchCategory Filter { get; set; } = SearchCategory.All;

    [ObservableProperty]
    public partial LibrarySortField SortField { get; set; } = LibrarySortField.Title;

    [ObservableProperty]
    public partial bool Descending { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<SearchSection> Sections { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlySet<SearchCategory> AvailableFilters { get; private set; } = new HashSet<SearchCategory>();

    public bool HasResults => Sections.Count > 0;

    // True until the streaming service has answered, when there is one to ask.
    public bool IsSearchingOnline => online.IsSearching;

    public LibrarySearchViewModel(IContentHubHost host, SearchNavigation navigation)
    {
        this.host = host;
        online = new CatalogSearchViewModel(host, navigation);
        online.Changed += (_, _) => ShowResults();
        online.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsSearchingOnline));
        dispatcher = DispatcherQueue.GetForCurrentThread();
        searchTimer = dispatcher.CreateTimer();
        searchTimer.Interval = TimeSpan.FromMilliseconds(DebounceMilliseconds);
        searchTimer.IsRepeating = false;
        searchTimer.Tick += (_, _) => ApplySearch();

        host.LibraryIndexer.IndexChanged += OnLibraryChanged;
        LibraryHiddenStore.Changed += OnLibraryChanged;
        StreamingLibraryStore.Changed += OnLibraryChanged;
        RebuildSnapshot();
    }

    partial void OnQueryChanged(string value) => RestartSearch();

    // Only typing is waited out: a choice is made once, and its results are expected at once.
    partial void OnFilterChanged(SearchCategory value) => SearchNow();

    partial void OnSortFieldChanged(LibrarySortField value) => SearchNow();

    partial void OnDescendingChanged(bool value) => SearchNow();

    // Results wait for typing to pause, so each keystroke does not run a search.
    private void RestartSearch()
    {
        searchTimer.Stop();
        searchTimer.Start();
    }

    // The library says so on the thread that scanned it.
    private void OnLibraryChanged(object? sender, EventArgs e) => dispatcher.TryEnqueue(() =>
    {
        if (disposed) return;
        RebuildSnapshot();
        ApplySearch();
    });

    // The rows are built once per catalog, not per keystroke. A catalog that has been replaced since
    // (the library or the hidden list changed) is picked up here, whichever change handler ran first.
    private RiseHubCatalog? CurrentCatalog()
    {
        var latest = host.HubCatalog;
        if (!ReferenceEquals(latest, catalog)) RebuildSnapshot(latest);
        return catalog;
    }

    private void RebuildSnapshot() => RebuildSnapshot(host.HubCatalog);

    private void RebuildSnapshot(RiseHubCatalog? latest)
    {
        catalog = latest;
        entries = LibrarySearch.BuildEntries(latest);
        StartLyricsIndexing(latest);
    }

    // Lyrics stored next to songs are read by the core; songs still without lyrics ask the lyrics extension,
    // whose answers are kept across catalog rebuilds so each song is only asked once.
    private void StartLyricsIndexing(RiseHubCatalog? target)
    {
        lyricsIndexCts?.Cancel();
        lyricsIndexCts?.Dispose();
        lyricsIndexCts = null;
        if (target is null) return;
        var cts = new CancellationTokenSource();
        lyricsIndexCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var missing = target.IndexSidecarLyrics();
                var hasLyricsExtension = ExtensionRegistry.IsLoaded("risems-ex-lyrics");
                foreach (var path in missing)
                {
                    if (token.IsCancellationRequested) return;
                    if (!extensionLyrics.TryGetValue(path, out var text))
                    {
                        if (!hasLyricsExtension) continue;
                        text = await ReadExtensionLyricsAsync(path).ConfigureAwait(false) ?? "";
                        extensionLyrics[path] = text;
                    }
                    if (text.Length > 0) target.SetLyrics(path, text);
                }
            }
            catch (ObjectDisposedException)
            {
                // The catalog was replaced while indexing; the new one indexes its own lyrics.
                return;
            }

            if (token.IsCancellationRequested) return;
            dispatcher.TryEnqueue(() =>
            {
                if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(Query))
                    ApplySearch();
            });
        }, token);
    }

    private static async Task<string?> ReadExtensionLyricsAsync(string path)
    {
        try
        {
            var payload = JsonSerializer.SerializeToElement(new JsonObject { ["path"] = path }, AppJsonContext.Default.JsonObject);
            var result = await ExtensionRegistry.Invoke("risems-ex-lyrics", "lyrics.readLocal", payload).ConfigureAwait(false);
            return result is { ValueKind: JsonValueKind.Object } obj &&
                obj.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;
        }
        catch (Exception ex)
        {
            AppLog.Append("library.log", $"The lyrics extension could not read {path}: {ex.Message}");
            return null;
        }
    }

    private void ApplySearch()
    {
        host.Run(() => online.SearchAsync(Query, Filter));
        ShowResults();
    }

    private void ShowResults()
    {
        var current = CurrentCatalog();
        var library = LibrarySearch.Search(current, entries, Query, Filter, SortField, Descending);
        var owned = library.ToDictionary(section => section.Category, section => section.Entries);
        var found = CategoryOrder.ToDictionary(category => category,
            category => SearchResultMatcher.Except(online.ResultsFor(category), owned.GetValueOrDefault(category, []), category));
        Sections = [.. SearchPage.Sections(Filter,
                library.Select(section => new SearchMatches(section.Category, section.Entries.Count)),
                found.Select(kind => new SearchMatches(kind.Key, kind.Value.Count)))
            .Select(section => new SearchSection(section.Category, section.IsOnline ? online.Provider : null,
                [.. (section.IsOnline ? found : owned)[section.Category].Take(section.Take)], section.HasMore))];

        var available = LibrarySearch.AvailableCategories(current, Query)
            .Concat(CategoryOrder.Where(category => online.ResultsFor(category).Count > 0))
            .ToHashSet();
        if (available.Count > 0) available.Add(SearchCategory.All);
        AvailableFilters = available;
    }

    // Runs the search at once, without waiting for the debounce. Used when the page opens with a query.
    public void SearchNow()
    {
        searchTimer.Stop();
        ApplySearch();
    }

    private bool disposed;

    public void Dispose()
    {
        disposed = true;
        lyricsIndexCts?.Cancel();
        lyricsIndexCts?.Dispose();
        searchTimer.Stop();
        online.Dispose();
        host.LibraryIndexer.IndexChanged -= OnLibraryChanged;
        LibraryHiddenStore.Changed -= OnLibraryChanged;
        StreamingLibraryStore.Changed -= OnLibraryChanged;
    }
}
