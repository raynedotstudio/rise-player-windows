using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using CommunityToolkit.WinUI.Controls;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>How each library page was last sorted and shown. A page asks for its choices by name, such as "Albums.Year".</summary>
internal static class HubViews
{
    private static Dictionary<string, string>? kept;

    private static bool Remembers => PlayerSettingsStore.Instance.IsOn(SettingKey.HubRememberViews);

    internal static string? Get(string name) => Remembers && Kept.TryGetValue(name, out var value) ? value : null;

    internal static bool IsOn(string name, bool usual) => Get(name) is { } value ? value == bool.TrueString : usual;

    internal static T Get<T>(string name, T usual) where T : struct, Enum =>
        Enum.TryParse<T>(Get(name), out var value) && Enum.IsDefined(value) ? value : usual;

    internal static void Set<T>(string name, T value) where T : notnull
    {
        if (!Remembers) return;
        Kept[name] = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        PlayerSettingsStore.Instance.Put(SettingKey.HubViews, JsonSerializer.Serialize(Kept, AppJsonContext.Default.DictionaryStringString));
    }

    /// <summary>Puts the cards of <paramref name="page"/> back in rows, if that is how they were left.</summary>
    internal static void RestoreLayout(Segmented layouts, string page)
    {
        var inRows = IsOn(page + ".Rows", false);
        layouts.Loaded += OnLoaded;

        // The control picks its first item by itself while it loads, so it is only told, and listened to, after that.
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            layouts.Loaded -= OnLoaded;
            layouts.DispatcherQueue.TryEnqueue(() =>
            {
                if (inRows) layouts.SelectedIndex = 1;
                layouts.Tag = IsReady;
            });
        }
    }

    internal static void KeepLayout(Segmented layouts, string page)
    {
        if (layouts.Tag is IsReady && layouts.IsLoaded && layouts.SelectedIndex >= 0) Set(page + ".Rows", layouts.SelectedIndex == 1);
    }

    private const string IsReady = "ready";

    private static Dictionary<string, string> Kept => kept ??= Read();

    private static Dictionary<string, string> Read()
    {
        try
        {
            return JsonSerializer.Deserialize(PlayerSettingsStore.Instance.Choice(SettingKey.HubViews), AppJsonContext.Default.DictionaryStringString) ?? [];
        }
        catch (JsonException)
        {
            // Nothing is kept yet, or it cannot be read.
            return [];
        }
    }
}
