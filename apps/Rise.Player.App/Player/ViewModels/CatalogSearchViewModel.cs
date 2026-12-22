using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>Where the search page's results open.</summary>
internal sealed record SearchNavigation(
    Action<LibraryHubEntry> OpenAlbum,
    Action<LibraryHubEntry> OpenArtist,
    Action<StreamingHomeItem> OpenPlaylist);

/// <summary>
/// The search page's results from the whole catalogue of the streaming service the user is signed in to. They arrive
/// after the library's, so <see cref="Changed"/> says when there is something new to show. Used on the UI thread.
/// </summary>
internal sealed partial class CatalogSearchViewModel(IContentHubHost host, SearchNavigation navigation) : ObservableObject, IDisposable
{
    private readonly Dictionary<SearchCategory, IReadOnlyList<LibraryHubEntry>> results = [];
    // The kinds whose further results have been asked for under the current query.
    private readonly HashSet<SearchCategory> furtherAsked = [];
    private StreamingSearchResults? firstResults;
    private int requestsRunning;
    private CancellationTokenSource? searchCts;
    private string searchedQuery = string.Empty;
    private SearchCategory wantedFilter;

    /// <summary>True while the service has yet to answer the current query.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>The service the results are from; null when there is none.</summary>
    public StreamingProvider? Provider { get; private set; }

    public event EventHandler? Changed;

    public IReadOnlyList<LibraryHubEntry> ResultsFor(SearchCategory category) => results.GetValueOrDefault(category, []);

    /// <summary>
    /// Searches for a query. Asking again for the one already searched keeps its results. With one kind chosen as the
    /// <paramref name="filter"/>, further results of that kind follow the first.
    /// </summary>
    public async Task SearchAsync(string query, SearchCategory filter)
    {
        var provider = PlayerSettingsStore.Instance.StreamingEnabled ? StreamingSessionStore.SignedInProvider : null;
        if (provider is null) query = string.Empty;
        wantedFilter = filter;
        if (query == searchedQuery && provider == Provider)
        {
            await SearchFurtherAsync();
            return;
        }

        Cancel();
        // The last query's results go at once: shown under a new query they would look like its answer.
        results.Clear();
        furtherAsked.Clear();
        firstResults = null;
        requestsRunning = 0;
        searchedQuery = query;
        Provider = provider;
        IsSearching = query.Length > 0;
        if (query.Length == 0) return;

        var cts = searchCts = new CancellationTokenSource();
        StreamingSearchResults? found;
        try
        {
            found = await StreamingCatalog.SearchAsync(query, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;

        // A search that failed is forgotten, so the same query can be tried again.
        if (found is null) searchedQuery = string.Empty;
        else Show(found);
        IsSearching = false;
        Changed?.Invoke(this, EventArgs.Empty);
        await SearchFurtherAsync();
    }

    // The first request gives a few of every kind. This reads on for the one that was chosen, once per query.
    private async Task SearchFurtherAsync()
    {
        var category = wantedFilter;
        // A kind with nothing on its first page has nothing on the next.
        if (firstResults?.Of(category) is not { Count: > 0 } first || searchCts is not { } cts || !furtherAsked.Add(category)) return;

        requestsRunning++;
        IsSearching = true;
        IReadOnlyList<StreamingHomeItem>? further;
        try
        {
            further = await StreamingCatalog.SearchFurtherAsync(searchedQuery, category, first, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;

        // Choosing the filter again after a failure tries again.
        if (further is null) furtherAsked.Remove(category);
        else results[category] = results[category].Concat(Cards(further, SizeOf(category))).ToArray();
        IsSearching = --requestsRunning > 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Cancel();

    private void Show(StreamingSearchResults found)
    {
        firstResults = found;
        foreach (var category in Enum.GetValues<SearchCategory>()) results[category] = Cards(found.Of(category), SizeOf(category));
    }

    private static LibraryCardSize SizeOf(SearchCategory category) =>
        category == SearchCategory.Videos ? LibraryCardSize.Small : LibraryCardSize.Medium;

    private LibraryHubEntry[] Cards(IReadOnlyList<StreamingHomeItem> items, LibraryCardSize size) =>
        items.Select(item => StreamingCardFactory.Create(
            item, size, play => StreamingCardFactory.Play(host, play),
            navigation.OpenAlbum, navigation.OpenPlaylist, navigation.OpenArtist, showSource: true)).ToArray();

    private void Cancel()
    {
        searchCts?.Cancel();
        searchCts?.Dispose();
        searchCts = null;
    }
}
