using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Rise.App.Player.Extensions;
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
    private readonly DispatcherQueue dispatcher;
    private readonly DispatcherQueueTimer searchTimer;
    private readonly DispatcherQueueTimer suggestTimer;
    private IReadOnlyDictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>> entries = new Dictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>>();
    private IReadOnlyList<IndexedMediaItem> visibleItems = Array.Empty<IndexedMediaItem>();
    private readonly ConcurrentDictionary<string, string> lyricsByPath = new(StringComparer.OrdinalIgnoreCase);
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
        StartLyricsIndexing();
    }

    private void StartLyricsIndexing()
    {
        lyricsIndexCts?.Cancel();
        lyricsIndexCts?.Dispose();
        var cts = new CancellationTokenSource();
        lyricsIndexCts = cts;
        var token = cts.Token;
        var songs = visibleItems.Where(i => !LibraryHubRules.IsVideo(i)).Select(i => i.Path).ToArray();
        if (songs.Length == 0) return;

        _ = Task.Run(async () =>
        {
            var addedAny = false;
            var hasLyricsExtension = ExtensionRegistry.IsLoaded("risems-ex-lyrics");
            foreach (var path in songs)
            {
                if (token.IsCancellationRequested) return;
                if (lyricsByPath.ContainsKey(path)) continue;

                var text = ReadSidecarLyrics(path);
                if (string.IsNullOrWhiteSpace(text) && hasLyricsExtension)
                {
                    try
                    {
                        var payload = JsonSerializer.SerializeToElement(new { path });
                        var res = await ExtensionRegistry.Invoke("risems-ex-lyrics", "lyrics.readLocal", payload).ConfigureAwait(false);
                        if (res is { ValueKind: JsonValueKind.Object } obj &&
                            obj.TryGetProperty("text", out var textProp) &&
                            textProp.ValueKind == JsonValueKind.String)
                        {
                            text = textProp.GetString();
                        }
                    }
                    catch { }
                }

                var normalized = LibrarySearch.NormalizeForSearch(text);
                lyricsByPath[path] = normalized;
                if (normalized.Length > 0) addedAny = true;
            }

            if (addedAny && !token.IsCancellationRequested)
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(Query))
                        ApplySearch();
                });
            }
        }, token);
    }

    private static string? ReadSidecarLyrics(string mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || mediaPath.Contains("://", StringComparison.Ordinal))
            return null;
        foreach (var ext in new[] { ".elrc", ".lrc", ".txt" })
        {
            try
            {
                var sidecar = Path.ChangeExtension(mediaPath, ext);
                if (string.IsNullOrWhiteSpace(sidecar) || !File.Exists(sidecar)) continue;
                var raw = File.ReadAllText(sidecar);
                return StripLrcTimestamps(raw);
            }
            catch { }
        }
        return null;
    }

    private static string StripLrcTimestamps(string raw) =>
        Regex.Replace(raw, @"\[[^\]]*\]|<[^>]*>", " ");

    private void ApplySuggestions()
    {
        Suggestions = LibrarySearch.Suggest(visibleItems, Query);
    }

    private void ApplySearch()
    {
        Sections = LibrarySearch.Search(entries, Query, Filter, SortField, Descending, lyricsByPath);
        HasResults = Sections.Count > 0;
        AvailableFilters = LibrarySearch.AvailableFilters(entries, Query, lyricsByPath);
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
    }
}
