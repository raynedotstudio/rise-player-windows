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
    private CancellationTokenSource? searchCts;
    private string searchedQuery = string.Empty;

    /// <summary>True while the service has yet to answer the current query.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>The service the results are from; null when there is none.</summary>
    public StreamingProvider? Provider { get; private set; }

    public event EventHandler? Changed;

    public IReadOnlyList<LibraryHubEntry> ResultsFor(SearchCategory category) => results.GetValueOrDefault(category, []);

    /// <summary>Searches for a query. Asking again for the one already searched keeps its results.</summary>
    public async Task SearchAsync(string query)
    {
        var provider = PlayerSettingsStore.Instance.StreamingEnabled ? StreamingSessionStore.SignedInProvider : null;
        if (provider is null) query = string.Empty;
        if (query == searchedQuery && provider == Provider) return;

        Cancel();
        // The last query's results go at once: shown under a new query they would look like its answer.
        results.Clear();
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
    }

    public void Dispose() => Cancel();

    private void Show(StreamingSearchResults found)
    {
        results[SearchCategory.Songs] = Cards(found.Songs);
        results[SearchCategory.Albums] = Cards(found.Albums);
        results[SearchCategory.Artists] = Cards(found.Artists);
        results[SearchCategory.Videos] = Cards(found.Videos, LibraryCardSize.Small);
        results[SearchCategory.Playlists] = Cards(found.Playlists);
    }

    private LibraryHubEntry[] Cards(IReadOnlyList<StreamingHomeItem> items, LibraryCardSize size = LibraryCardSize.Medium) =>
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
