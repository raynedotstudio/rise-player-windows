using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using CommunityToolkit.WinUI.Controls;

namespace Rise.App.Player.Services;

/// <summary>How each library page was last sorted and shown. A page asks for its choices by name, such as "Albums.Year".</summary>
internal static class HubViews
{
    internal static bool IsOn(string name, bool usual) => PlayerSettingsStore.ChosenView(name) is { } value ? value == bool.TrueString : usual;

    internal static T Get<T>(string name, T usual) where T : struct, Enum =>
        Enum.TryParse<T>(PlayerSettingsStore.ChosenView(name), out var value) && Enum.IsDefined(value) ? value : usual;

    internal static void Set<T>(string name, T value) where T : notnull =>
        PlayerSettingsStore.ChooseView(name, Convert.ToString(value, CultureInfo.InvariantCulture)!);

    /// <summary>How the cards of <paramref name="page"/> were left.</summary>
    internal static CardLayout LayoutOf(string page) =>
        IsOn(page + ".Flow", false) ? CardLayout.CoverFlow : IsOn(page + ".Rows", false) ? CardLayout.Horizontal : CardLayout.Vertical;

    /// <summary>Has the switch show how the cards of <paramref name="page"/> were left. The page shows them so by itself.</summary>
    internal static void RestoreLayout(Segmented layouts, string page)
    {
        var layout = LayoutOf(page);
        layouts.Loaded += OnLoaded;

        // The control picks its first item by itself while it loads, so it is only told, and listened to, after that.
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            layouts.Loaded -= OnLoaded;
            layouts.DispatcherQueue.TryEnqueue(() =>
            {
                layouts.SelectedIndex = (int)layout;
                layouts.Tag = IsReady;
            });
        }
    }

    /// <summary>What the user has just chosen for <paramref name="page"/>, or null when the switch changed by itself.</summary>
    internal static CardLayout? KeepLayout(Segmented layouts, string page)
    {
        if (layouts.Tag is not IsReady || !layouts.IsLoaded || layouts.SelectedIndex < 0) return null;
        var layout = (CardLayout)layouts.SelectedIndex;
        Set(page + ".Rows", layout == CardLayout.Horizontal);
        Set(page + ".Flow", layout == CardLayout.CoverFlow);
        return layout;
    }

    private const string IsReady = "ready";
}
