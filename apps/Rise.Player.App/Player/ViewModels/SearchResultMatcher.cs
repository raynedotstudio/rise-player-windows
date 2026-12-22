using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player.ViewModels;

/// <summary>Leaves out of a service's search results what the library's results already list.</summary>
internal static class SearchResultMatcher
{
    /// <summary>The <paramref name="found"/> that are not among <paramref name="owned"/>, both of one category.</summary>
    public static IReadOnlyList<LibraryHubEntry> Except(IReadOnlyList<LibraryHubEntry> found, IReadOnlyList<LibraryHubEntry> owned, SearchCategory category)
    {
        if (found.Count == 0 || owned.Count == 0) return found;
        // By title first: few results share one, so the closer look is at a handful of entries.
        var byTitle = owned.ToLookup(entry => entry.Title.Trim(), StringComparer.OrdinalIgnoreCase);
        return found.Where(entry => !byTitle[entry.Title.Trim()].Any(own => IsSame(own, entry, category))).ToArray();
    }

    private static bool IsSame(LibraryHubEntry own, LibraryHubEntry found, SearchCategory category) => category switch
    {
        // An artist is its name, which is the title.
        SearchCategory.Artists => true,
        // The same song on another album (live, remastered) is another song.
        SearchCategory.Songs => AlbumIdentity.IsAlbum(own.Title, own.Artist, found.Title, found.Artist) &&
            (own.Album.Length == 0 || found.Album.Length == 0 || string.Equals(own.Album.Trim(), found.Album.Trim(), StringComparison.OrdinalIgnoreCase)),
        _ => AlbumIdentity.IsAlbum(own.Title, own.Artist, found.Title, found.Artist),
    };
}
