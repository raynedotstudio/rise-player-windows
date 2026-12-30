using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>Makes a settings card open a group of settings in a dialog.</summary>
public static class SettingsGroupCard
{
    public static readonly DependencyProperty OpensProperty = DependencyProperty.RegisterAttached(
        "Opens", typeof(string), typeof(SettingsGroupCard), new PropertyMetadata(null, OnOpensChanged));

    public static string GetOpens(SettingsCard card) => (string)card.GetValue(OpensProperty);

    public static void SetOpens(SettingsCard card, string value) => card.SetValue(OpensProperty, value);

    private static void OnOpensChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingsCard card || e.NewValue is not string name) return;
        var group = System.Enum.Parse<SettingsGroup>(name);
        card.IsClickEnabled = true;
        card.Click += (_, _) => VisualTreeHelpers.FindAncestor<SettingsView>(card)?.OpenGroup(group);
    }
}
