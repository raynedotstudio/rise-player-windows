using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

// State for the media search page: the query, filter, sort and view choices, and the grouped results.
// Search runs on the library catalog in the Rust core; rows are built once per catalog, so typing only maps results.
internal sealed partial class LibrarySearchViewModel : ObservableObject, IDisposable
{
    private const int DebounceMilliseconds = 250;

    private readonly IContentHubHost host;
    private readonly DispatcherQueue dispatcher;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly DispatcherQueueTimer suggestTimer;
    private RiseHubCatalog? catalog;
    private IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> entries = new Dictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>>();
    private readonly ConcurrentDictionary<string, string> extensionLyrics = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? lyricsIndexCts;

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
        dispatcher = DispatcherQueue.GetForCurrentThread();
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
        StreamingLibraryStore.Changed += OnLibraryChanged;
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
            var payload = JsonSerializer.SerializeToElement(new { path });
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

    private void ApplySuggestions()
    {
        Suggestions = LibrarySearch.Suggest(CurrentCatalog(), Query);
    }

    private void ApplySearch()
    {
        var current = CurrentCatalog();
        Sections = LibrarySearch.Search(current, entries, Query, Filter, SortField, Descending);
        HasResults = Sections.Count > 0;
        AvailableFilters = LibrarySearch.AvailableFilters(current, Query);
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
        lyricsIndexCts?.Cancel();
        lyricsIndexCts?.Dispose();
        searchTimer.Stop();
        suggestTimer.Stop();
        host.LibraryIndexer.IndexChanged -= OnLibraryChanged;
        LibraryHiddenStore.Changed -= OnLibraryChanged;
        StreamingLibraryStore.Changed -= OnLibraryChanged;
    }
}
