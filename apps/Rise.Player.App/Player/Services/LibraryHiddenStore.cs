using System;
using System.Collections.Generic;

namespace Rise.App.Player.Services;

// Files the user has hidden from the library. They stay on disk and reappear when unhidden.
// Kept as a list in the settings file; the core compares paths without regard to case.
internal static class LibraryHiddenStore
{
    private const string Key = "Library.HiddenPaths";

    internal static event EventHandler? Changed;

    internal static IReadOnlySet<string> Paths => new HashSet<string>(Load(), StringComparer.OrdinalIgnoreCase);

    internal static void Hide(IEnumerable<string> paths) => Change(() => PlayerSettings.Store.ListAdd(Key, paths));

    internal static void Unhide(IEnumerable<string> paths) => Change(() => PlayerSettings.Store.ListRemove(Key, paths));

    internal static void UnhideAll() => Change(() => PlayerSettings.Store.Remove(Key));

    private static IReadOnlyList<string> Load()
    {
        try
        {
            return PlayerSettings.Store.GetList(Key);
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not read hidden library items: {ex}");
            return Array.Empty<string>();
        }
    }

    private static void Change(Action change)
    {
        try
        {
            change();
            Changed?.Invoke(null, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not save hidden library items: {ex}");
            throw;
        }
    }
}
