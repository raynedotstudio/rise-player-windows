using System.Collections.Generic;

namespace Rise.App.Player;

/// <summary>
/// One group of search results: the library's, or a streaming service's when <paramref name="Provider"/> names one.
/// <paramref name="HasMore"/> is true when only the first of the matches are listed.
/// </summary>
internal sealed record SearchSection(SearchCategory Category, StreamingProvider? Provider, IReadOnlyList<LibraryHubEntry> Entries, bool HasMore);
