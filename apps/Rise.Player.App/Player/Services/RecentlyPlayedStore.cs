using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library.Native;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed record RecentlyPlayedItem(string Path, string Title, string Artist, string Album, bool IsVideo)
{
    public string Subtitle => string.Join(" \u00B7 ", new[] { Artist, Album }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string Glyph => IsVideo ? "\uE714" : "\uE8D6";

    public Microsoft.UI.Xaml.Visibility SubtitleVisibility =>
        string.IsNullOrEmpty(Subtitle) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
}

// Keeps the recently played list in settings. The list rules (newest first, one entry per path, a limit, and
// the stored format) live in the Rust core; the stored value is an opaque string to this class.
internal static class RecentlyPlayedStore
{
    private const string Key = "Player.RecentlyPlayed";
    // A change reads the list and writes it back, so two at once would lose one of them.
    private static readonly object Gate = new();

    internal static IReadOnlyList<RecentlyPlayedItem> Load()
    {
        if (!PlayerSettingsStore.Instance.ShowRecentMedia) return Array.Empty<RecentlyPlayedItem>();
        try
        {
            return RiseRecent.Parse(Stored)
                .Select(item => new RecentlyPlayedItem(item.Path, item.Title, item.Artist, item.Album, item.IsVideo))
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not read recently played: {ex}");
            return Array.Empty<RecentlyPlayedItem>();
        }
    }

    // Streams and discs have no stable path to return to, so they are not recorded.
    internal static void Record(MediaProperties properties)
    {
        if (!PlayerSettingsStore.Instance.ShowRecentMedia) return;
        if (properties.IsStream || string.IsNullOrWhiteSpace(properties.Path) || MediaSource.IsDisc(properties.Path)) return;
        var item = new RecentItem(properties.Path, properties.Title ?? "", properties.Artist ?? "", properties.Album ?? "", properties.IsVideo);
        Save(stored => RiseRecent.Record(stored, item));
    }

    internal static void Remove(RecentlyPlayedItem item) => Save(stored => RiseRecent.Remove(stored, item.Path));

    internal static void Clear()
    {
        try { lock (Gate) PlayerSettings.Store.Remove(Key); }
        catch (Exception ex) { AppLog.Append("settings.log", $"Could not clear recently played: {ex}"); }
    }

    private static string Stored => PlayerSettings.Store.GetString(Key) ?? "";

    private static void Save(Func<string, string> change)
    {
        try
        {
            lock (Gate)
            {
                var updated = change(Stored);
                if (updated.Length == 0)
                    PlayerSettings.Store.Remove(Key);
                else
                    PlayerSettings.Store.Set(Key, updated);
            }
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not update recently played: {ex}");
        }
    }
}
