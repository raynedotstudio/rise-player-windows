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
    private readonly SearchPage page = StreamingShell.Client.OpenSearchPage();
    private StreamingSearchResults? firstResults;
    private CancellationTokenSource? searchCts;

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
        var provider = PlayerSettingsStore.Instance.StreamingEnabled ? StreamingSessionStore.First : null;
        var step = page.Look(query, provider, filter);
        if (step.IsNew)
        {
            Cancel();
            searchCts = new CancellationTokenSource();
            results.Clear();
            firstResults = null;
            Provider = provider;
        }
        IsSearching = step.IsSearching;
        if (searchCts is not { } cts) return;
        while (step.Ask is { } question)
        {
            SearchCategory[]? kinds;
            try
            {
                kinds = question.Category == SearchCategory.All
                    ? Show(await StreamingCatalog.SearchAsync(question.Query, cts.Token), cts)
                    : Append(question.Category, await StreamingCatalog.SearchFurtherAsync(question.Query, question.Category, firstResults!.Of(question.Category), cts.Token), cts);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (cts.IsCancellationRequested || page.Answered(question, kinds) is not { } next) return;
            step = next;
            IsSearching = step.IsSearching;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Cancel();
        page.Dispose();
    }

    // Both give the kinds that were found: null when the service did not answer.
    private SearchCategory[]? Show(StreamingSearchResults? found, CancellationTokenSource search)
    {
        if (found is null || search.IsCancellationRequested) return null;
        firstResults = found;
        foreach (var category in Enum.GetValues<SearchCategory>()) results[category] = Cards(found.Of(category), SizeOf(category));
        return [.. results.Keys.Where(category => results[category].Count > 0)];
    }

    private SearchCategory[]? Append(SearchCategory category, IReadOnlyList<StreamingHomeItem>? further, CancellationTokenSource search)
    {
        if (further is null || search.IsCancellationRequested) return null;
        results[category] = [.. results[category], .. Cards(further, SizeOf(category))];
        return [category];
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
