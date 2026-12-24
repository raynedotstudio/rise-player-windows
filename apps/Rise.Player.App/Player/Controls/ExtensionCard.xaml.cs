using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

// One extension row. Raises Install or Remove so the hosting page decides how to confirm and run the action.
public sealed partial class ExtensionCard : UserControl
{
    public ExtensionCard()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(ExtensionListItem), typeof(ExtensionCard), new PropertyMetadata(null));

    public ExtensionListItem? Item
    {
        get => (ExtensionListItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    internal Visibility RemoveButtonVisibility =>
        Item is { IsInstalled: true } ? Visibility.Visible : Visibility.Collapsed;

    // Uses the extension's PNG when it has one, otherwise the glyph.
    internal IconElement? HeaderIconFor(ExtensionListItem? item) =>
        ExtensionIcons.Create(item?.IconPath, item?.Glyph);

    public event EventHandler<ExtensionListItem>? InstallRequested;

    public event EventHandler<ExtensionListItem>? RemoveRequested;

    private void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) InstallRequested?.Invoke(this, item);
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) RemoveRequested?.Invoke(this, item);
    }
}
