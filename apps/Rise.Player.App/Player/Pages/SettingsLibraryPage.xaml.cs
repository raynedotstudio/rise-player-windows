using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Specialized;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class SettingsLibraryPage : UserControl
{
    private bool initializing;

    private PlayerViewModel viewModel = null!;

    public SettingsLibraryPage()
    {
        InitializeComponent();
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LibraryFolderItem folder } &&
            ViewModel.RemoveFolderCommand.CanExecute(folder))
        {
            ViewModel.RemoveFolderCommand.Execute(folder);
        }
    }

    public PlayerViewModel ViewModel
    {
        get => viewModel;
        set
        {
            if (viewModel is not null) Unsubscribe(viewModel);
            viewModel = value;
            viewModel.LibraryFolders.CollectionChanged += OnLibraryFoldersChanged;
            viewModel.LibraryIndexer.IndexChanged += OnLibraryIndexChanged;
            UpdateSummary();
        }
    }

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void ExpandLibraryLocations() => LibraryLocationsExpander.IsExpanded = true;

    internal void ExpandCdRipping()
    {
        CdRippingExpander.IsExpanded = true;
        DispatcherQueue.TryEnqueue(() => CdRippingExpander.StartBringIntoView());
    }

    /// <summary>Stops following the library, which would otherwise keep the page for good.</summary>
    internal void Close() => Unsubscribe(viewModel);

    private void Unsubscribe(PlayerViewModel previous)
    {
        previous.LibraryFolders.CollectionChanged -= OnLibraryFoldersChanged;
        previous.LibraryIndexer.IndexChanged -= OnLibraryIndexChanged;
    }

    private void OnLibraryFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateSummary();

    private void OnLibraryIndexChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(UpdateSummary);

    private void UpdateSummary() => LibraryLocationsExpander.Description = viewModel.LibrarySummary;

    internal void SyncFromState()
    {
        initializing = true;
        try
        {
            UpdateSummary();
            AmmContextMenuExpander.Visibility = ShellContextMenuRegistrar.IsAmmInstalled() ? Visibility.Visible : Visibility.Collapsed;
            ComboBoxTagHelper.SelectByTag(CdRipFormatCombo, Preferences.CdRipFormat, selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(CdRipBitrateCombo, Preferences.CdRipBitrate.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
            UpdateCdRipBitrateEnabled();
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnCdRipFormatSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || CdRipFormatCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (string.IsNullOrEmpty(tag)) return;
        Preferences.CdRipFormat = tag;
        UpdateCdRipBitrateEnabled();
    }

    private void OnCdRipBitrateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || CdRipBitrateCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate))
            Preferences.CdRipBitrate = bitrate;
    }

    private void UpdateCdRipBitrateEnabled()
    {
        var lossless = CdRipFormat.Of(Preferences.CdRipFormat).IsLossless;
        CdRipBitrateCombo.IsEnabled = !lossless;
        CdRipBitrateCard.Opacity = lossless ? 0.5 : 1;
    }
}
