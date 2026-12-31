using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A question for the service. <see cref="SearchCategory.All"/> asks for a few results of every kind, and another for those of that kind that follow.</summary>
public sealed record SearchQuestion(long Number, string Query, SearchCategory Category);

/// <summary>What a search page does next.</summary>
/// <param name="IsNew">It is another search: the results there are go at once, and nothing that was asked is waited for.</param>
/// <param name="IsSearching">Whether the service has yet to answer.</param>
public sealed record SearchStep(long Number, bool IsNew, SearchQuestion? Ask, bool IsSearching);

/// <summary>How many results of a kind there are.</summary>
public sealed record SearchMatches(SearchCategory Category, int Count);

/// <param name="IsOnline">From the service and not the library.</param>
/// <param name="Take">How many of them are listed.</param>
public sealed record SearchSectionPlan(SearchCategory Category, bool IsOnline, int Take, bool HasMore);

/// <summary>Something that was found and could be shown above all else.</summary>
public sealed record SearchCandidate(SearchCategory Category, bool IsOnline, string Title);

/// <summary>What a search page asks a streaming service as the listener types and chooses, and which results it lists.</summary>
public sealed class SearchPage : IDisposable
{
    private readonly StreamingClient client;
    private readonly long page;

    internal SearchPage(StreamingClient client, long page) => (this.client, this.page) = (client, page);

    /// <summary>The listener searches for something, or for the same with another filter. The provider is the service there is to ask.</summary>
    public SearchStep Look(string query, StreamingProvider? provider, SearchCategory filter) => client.AskSearchPage("look", new RiseArguments()
        .Add("page", page).Add("query", query).Add("provider", provider, Json.NullableStreamingProvider).Add("filter", filter, Json.SearchCategory))!;

    /// <summary>
    /// The service has answered with results of these kinds; null when it failed. Null when the page has searched for
    /// something else since.
    /// </summary>
    public SearchStep? Answered(SearchQuestion question, SearchCategory[]? kinds) => client.AskSearchPage("answered", new RiseArguments()
        .Add("page", page).Add("question", question, Json.SearchQuestion).Add("kinds", kinds, Json.SearchCategoryArray!));

    /// <summary>
    /// The sections of the page: the library's in the order they come, each followed by the service's of its kind, and
    /// then those that only the service has.
    /// </summary>
    public static SearchSectionPlan[] Sections(SearchCategory filter, IEnumerable<SearchMatches> library, IEnumerable<SearchMatches> online) =>
        Ask("search.sections", With("filter", filter, Json.SearchCategory).Add("library", library.ToArray(), Json.SearchMatchesArray)
            .Add("online", online.ToArray(), Json.SearchMatchesArray), Json.SearchSectionPlanArray)!;

    /// <summary>The place of the candidate whose name is nearest to the query; null when there are none. They come in the order they are listed.</summary>
    public static int? Top(string query, IEnumerable<SearchCandidate> candidates) =>
        Ask("search.top", With("query", query).Add("candidates", candidates.ToArray(), Json.SearchCandidateArray), Json.NullableInt32);

    public void Dispose() => client.CloseSearchPage(page);
}
