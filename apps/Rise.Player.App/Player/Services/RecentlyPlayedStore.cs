using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library.Native;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed record RecentlyPlayedItem(string Path, string Title, string Artist, string Album, bool IsVideo, string? ArtworkUrl = null,
    IReadOnlyList<string>? Elsewhere = null)
{
    public string Subtitle => string.Join(" \u00B7 ", new[] { Artist, Album }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string Glyph => IsVideo ? "\uE714" : "\uE8D6";

    public Microsoft.UI.Xaml.Visibility SubtitleVisibility =>
        string.IsNullOrEmpty(Subtitle) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
}

// What was played lately. The list and its rules (what is kept, in what order, how many, and whether the user wants
// one at all) live in the Rust core's settings file.
internal static class RecentlyPlayedStore
{
    internal static IReadOnlyList<RecentlyPlayedItem> Load()
    {
        try
        {
            return PlayerSettingsStore.File.Recent()
                .Select(item => new RecentlyPlayedItem(item.Path, item.Title, item.Artist, item.Album, item.IsVideo, item.ArtworkUrl, item.Elsewhere))
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not read recently played: {ex}");
            return Array.Empty<RecentlyPlayedItem>();
        }
    }

    internal static void Record(MediaProperties properties, string? artworkUrl) => Change(settings => settings.RecentRecord(new RecentItem(
        properties.Path ?? "", properties.Title ?? "", properties.Artist ?? "", properties.Album ?? "", properties.IsVideo, artworkUrl)));

    internal static void Update(RecentlyPlayedItem item) => Change(settings => settings.RecentUpdate(new RecentItem(
        item.Path, item.Title, item.Artist, item.Album, item.IsVideo, item.ArtworkUrl)));

    internal static void Remove(RecentlyPlayedItem item) => Change(settings => settings.RecentClear(item.Path));

    internal static void Clear() => Change(settings => settings.RecentClear());

    private static void Change(Action<RiseSettings> change)
    {
        try
        {
            change(PlayerSettingsStore.File);
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not update recently played: {ex}");
        }
    }
}
