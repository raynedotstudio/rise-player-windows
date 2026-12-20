using System.Collections.Generic;
using Rise.Library;

namespace Rise.App.Player;

// A semantic-zoom header: a run of hub entries that share a key, such as a letter or album name.
[WinRT.GeneratedBindableCustomProperty]
public sealed partial class LibraryHubGroup : List<LibraryHubEntry>
{
    public LibraryHubGroup(string key, IEnumerable<LibraryHubEntry> items) : base(items)
    {
        Key = key;
    }

    public string Key { get; }

    // True for an A-Z letter with no items. Used by the zoomed-out view to disable the tile.
    public bool IsEmpty { get; init; }

    public bool IsEnabledLetter => !IsEmpty;
}
