using System;
using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player.ViewModels;

/// <summary>Leaves out of a service's search results what the library's results already list.</summary>
internal static class SearchResultMatcher
{
    /// <summary>The <paramref name="found"/> that are not among <paramref name="owned"/>, both of one category.</summary>
    public static IReadOnlyList<LibraryHubEntry> Except(IReadOnlyList<LibraryHubEntry> found, IReadOnlyList<LibraryHubEntry> owned, SearchCategory category)
    {
        if (found.Count == 0 || owned.Count == 0) return found;
        var kind = category switch { SearchCategory.Songs => "songs", SearchCategory.Artists => "artists", _ => "others" };
        var places = Ask("albums.notOwned", With("kind", kind)
            .Add("found", Names(found), Json.FoundDtoArray)
            .Add("owned", Names(owned), Json.FoundDtoArray), Json.Int32Array)!;
        return Array.ConvertAll(places, place => found[place]);
    }

    private static FoundDto[] Names(IReadOnlyList<LibraryHubEntry> entries) =>
        entries.Select(entry => new FoundDto(entry.Title, entry.Artist, entry.Album)).ToArray();
}
