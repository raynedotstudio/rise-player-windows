using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Rise.App.Player;

public sealed partial class HomePage : UserControl
{
    private const double MaxContentWidth = 920;
    private int currentColumns = -1;

    public PlayerViewModel ViewModel { get; }

    public event EventHandler? SettingsRequested;
    public event EventHandler? ContentHubRequested;

    public HomePage(PlayerViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += (_, _) => UpdateResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width);
        ViewModel.PropertyChanged += OnViewModelChanged;
        MountHomeAction();
        ViewModel.RefreshRecentlyPlayed();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.HasAudioCd) or nameof(PlayerViewModel.HasDvd) or nameof(PlayerViewModel.HasRecentlyPlayed))
            UpdateResponsiveLayout(ActualWidth, forceReflow: true);
        else if (e.PropertyName == nameof(PlayerViewModel.HomeActionElement))
            MountHomeAction();
    }

    // Mounts the element an extension attached to the home action slot. The row stays hidden until one exists.
    private void MountHomeAction()
    {
        HomeActionHost.Content = ViewModel.HomeActionElement;
        HomeActionHost.Visibility = ViewModel.HomeActionElement is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateResponsiveLayout(double width, bool forceReflow = false)
    {
        if (width <= 0) return;

        var compact = width < 540;
        LayoutRoot.Padding = compact ? new Thickness(16, 16, 16, 20) : new Thickness(28, 24, 28, 28);
        // Set the width explicitly so the content can never be wider than the window.
        LayoutRoot.Width = Math.Min(MaxContentWidth, width);

        var columns = width >= 760 ? 3 : width >= 540 ? 2 : 1;
        if (columns != currentColumns)
        {
            currentColumns = columns;
            CardsGrid.ColumnDefinitions.Clear();
            for (var i = 0; i < columns; i++)
                CardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            CardsGrid.ColumnSpacing = columns == 1 ? 0 : 6;
            forceReflow = true;
        }

        if (!forceReflow) return;

        var cards = new[] { FilesCard, FolderCard, UrlCard, AudioCdCard, DvdCard };
        var visible = cards.Where(c => c.Visibility == Visibility.Visible).ToList();
        var rows = (visible.Count + columns - 1) / columns;

        CardsGrid.RowDefinitions.Clear();
        for (var i = 0; i < rows; i++)
            CardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        CardsGrid.RowSpacing = rows <= 1 ? 0 : 6;

        for (var i = 0; i < visible.Count; i++)
        {
            var card = visible[i];
            Grid.SetRow(card, i / columns);
            Grid.SetColumn(card, i % columns);
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
        => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnContentHubClick(object sender, RoutedEventArgs e)
        => ContentHubRequested?.Invoke(this, EventArgs.Empty);

    private void OnRecentElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Button button && sender.ItemsSourceView.GetAt(args.Index) is RecentlyPlayedItem item)
            button.Tag = item;
    }

    // The flyout belongs to the tile it opened from, so its target identifies the item.
    private RecentlyPlayedItem? contextItem;

    private void OnRecentFlyoutOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout) return;

        contextItem = (flyout.Target as Button)?.Tag as RecentlyPlayedItem;
        foreach (var entry in flyout.Items)
        {
            if (entry is MenuFlyoutItem { Text: "Properties" } props)
                props.Visibility = (ExtensionRegistry.CanOpenProperties && MediaSource.Allows(contextItem?.Path, MediaActions.Properties)).ToVisibility();
            else if (entry is MenuFlyoutItem { Tag: "feedback" } feedback)
                feedback.Visibility = ExtensionRegistry.Handles(ExtensionRegistry.FeedbackUriRequest).ToVisibility();
        }
    }

    private void OnFeedbackClick(object sender, RoutedEventArgs e)
        => ViewModel.Run(() => ExtensionRegistry.OpenLinkAsync(ExtensionRegistry.FeedbackUriRequest));

    private void OnRecentPlayClick(object sender, RoutedEventArgs e)
    {
        if (contextItem != null)
            ViewModel.Run(() => ViewModel.OpenRecentAsync(contextItem));
    }

    private void OnRecentPropertiesClick(object sender, RoutedEventArgs e)
    {
        if (contextItem != null)
            _ = ExtensionRegistry.OpenPropertiesForPathAsync(contextItem.Path);
    }

    private void OnRecentTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RecentlyPlayedItem item })
            ViewModel.Run(() => ViewModel.OpenRecentAsync(item));
    }

    private void OnRemoveRecentClick(object sender, RoutedEventArgs e)
    {
        if (contextItem != null)
            ViewModel.RemoveRecentlyPlayed(contextItem);
    }

    private void OnClearRecentClick(object sender, RoutedEventArgs e)
        => ViewModel.ClearRecentlyPlayed();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!ViewModel.CanOpenSource || !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Play in Rise Player";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!ViewModel.CanOpenSource || !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        var dataView = e.DataView;
        ViewModel.Run(async () =>
        {
            var items = await dataView.GetStorageItemsAsync();
            var files = items.OfType<StorageFile>()
                .Select(item => item.Path)
                .Where(MediaFormats.IsSupported)
                .ToList();

            if (files.Count > 0)
                await ViewModel.OpenAsync(files);
        });
    }
}
