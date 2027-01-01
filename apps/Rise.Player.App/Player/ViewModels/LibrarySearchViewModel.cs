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
using Rise.App.Player.Helpers;

namespace Rise.App.Player.ViewModels;

// State for the media search page: the query, filter and sort choices, and the grouped results.
// The library is searched in the Rust core, whose rows are built once per catalog, so its results show at once. The
// streaming service's whole catalogue is searched as well (CatalogSearchViewModel), and joins them when it answers.
internal sealed partial class LibrarySearchViewModel : ObservableObject, IDisposable
{
    // Short, as the search does not hold up the typing.
    private const int DebounceMilliseconds = 120;

    private static readonly SearchCategory[] CategoryOrder =
        [SearchCategory.Songs, SearchCategory.Albums, SearchCategory.Artists, SearchCategory.Videos, SearchCategory.Playlists];

    private readonly IContentHubHost host;
    private readonly DispatcherQueue dispatcher;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly CatalogSearchViewModel online;
    private RiseHubCatalog? catalog;
    private Task<IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>>> entries = null!;
    // What the library had for the last search, which the service's results join.
    private LibraryResults library = new([], []);
    private int searchNumber;
    private readonly ConcurrentDictionary<string, string> extensionLyrics = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? lyricsIndexCts;

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    /// <summary>The genre that is looked around in while nothing is typed.</summary>
    [ObservableProperty]
    public partial string? Genre { get; private set; }

    /// <summary>Whether there is anything to show results of.</summary>
    public bool IsSearching => Genre is not null || !string.IsNullOrWhiteSpace(Query);

    /// <summary>What is most likely meant, of <see cref="Sections"/>; null while there is no saying.</summary>
    public (SearchSection Section, LibraryHubEntry Entry)? Top { get; private set; }

    /// <summary>Raised when the library has other songs, or shows others.</summary>
    public event Action? LibraryChanged;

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
        searchTimer.OnTick(this, static search => search.ApplySearch());

        host.LibraryIndexer.IndexChanged += OnLibraryChanged;
        LibraryHiddenStore.Changed += OnLibraryChanged;
        StreamingLibraryStore.Changed += OnLibraryChanged;
        RebuildSnapshot();
    }

    partial void OnQueryChanged(string value)
    {
        if (value.Length > 0) Genre = null;
        RestartSearch();
    }

    /// <summary>Shows what the library has of a genre, or nothing for null.</summary>
    public void Browse(string? genre)
    {
        Query = string.Empty;
        Genre = genre;
        SearchNow();
    }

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
        LibraryChanged?.Invoke();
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
        entries = Task.Run(() => LibrarySearch.BuildEntries(latest));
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
        host.Run(SearchLibraryAsync);
    }

    private sealed record LibraryResults(
        IReadOnlyList<(SearchCategory Category, IReadOnlyList<LibraryHubEntry> Entries)> Sections, IReadOnlyList<SearchCategory> Available);

    // Away from the window, so that typing stays smooth however large the library is.
    private async Task SearchLibraryAsync()
    {
        var number = ++searchNumber;
        var current = CurrentCatalog();
        var (rows, query, genre, filter, sort, descending) = (entries, Query, Genre, Filter, SortField, Descending);
        LibraryResults found;
        try
        {
            found = await Task.Run(async () =>
            {
                if (genre is null)
                    return new LibraryResults(LibrarySearch.Search(current, await rows.ConfigureAwait(false), query, filter, sort, descending),
                        [.. LibrarySearch.AvailableCategories(current, query)]);
                var all = LibrarySearch.OfGenre(current, genre, SearchCategory.All, sort, descending);
                return new LibraryResults([.. all.Where(section => filter == SearchCategory.All || section.Category == filter)],
                    [.. all.Select(section => section.Category)]);
            });
        }
        // The library was replaced meanwhile, which searches it again.
        catch (ObjectDisposedException) { return; }
        if (disposed || number != searchNumber) return;
        library = found;
        ShowResults();
    }

    private void ShowResults()
    {
        var owned = library.Sections.ToDictionary(section => section.Category, section => section.Entries);
        var found = CategoryOrder.ToDictionary(category => category,
            category => SearchResultMatcher.Except(online.ResultsFor(category), owned.GetValueOrDefault(category, []), category));
        SearchSection[] sections = [.. SearchPage.Sections(Filter,
                library.Sections.Select(section => new SearchMatches(section.Category, section.Entries.Count)),
                found.Select(kind => new SearchMatches(kind.Key, kind.Value.Count)))
            .Select(section => new SearchSection(section.Category, section.IsOnline ? online.Provider : null,
                [.. (section.IsOnline ? found : owned)[section.Category].Take(section.Take)], section.HasMore))];
        Top = Genre is null && Filter == SearchCategory.All ? TopOf(sections) : null;
        Sections = sections;

        var available = library.Available
            .Concat(CategoryOrder.Where(category => online.ResultsFor(category).Count > 0))
            .ToHashSet();
        if (available.Count > 0) available.Add(SearchCategory.All);
        AvailableFilters = available;
    }

    // The first few of each kind are the nearest it has.
    private const int CandidatesOfEach = 4;

    private (SearchSection Section, LibraryHubEntry Entry)? TopOf(IEnumerable<SearchSection> sections)
    {
        var candidates = sections.SelectMany(section => section.Entries.Take(CandidatesOfEach).Select(entry => (section, entry))).ToArray();
        var top = SearchPage.Top(Query, candidates.Select(it => new SearchCandidate(it.section.Category, it.section.Provider is not null, it.entry.Title)));
        return top is { } at ? candidates[at] : null;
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
