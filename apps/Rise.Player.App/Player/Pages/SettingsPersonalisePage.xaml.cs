using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using CommunityToolkit.WinUI.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class SettingsPersonalisePage : UserControl
{
    private bool initializing;

    private readonly Dictionary<TransportSection, ObservableCollection<TransportChip>> layoutItems = new();
    private TransportControl? draggedLayoutControl;

    public SettingsPersonalisePage()
    {
        InitializeComponent();
        InitializeNowPlayingSettings();
        WireColorPickerButtons();
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
    }

    // Shrinks fixed-width controls on narrow sidebars so no setting is ever clipped.
    private void ApplyResponsiveWidths(double width)
    {
        if (width <= 0) return;
        ResponsiveWidth.SetMinimum(ThemeCombo, 180, width);
        ResponsiveWidth.SetMinimum(AccentColourCombo, 180, width);
        ResponsiveWidth.SetMinimum(WindowBackgroundCombo, 180, width);
        ResponsiveWidth.SetMinimum(VisualisationCombo, 180, width);
        ResponsiveWidth.SetMinimum(VisualiserColourSourceCombo, 180, width);
        ResponsiveWidth.SetMinimum(DismissControlsCombo, 180, width);
        ResponsiveWidth.SetMinimum(PresetPicker, 180, width);
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    private SettingsViewModel settings = null!;

    internal SettingsViewModel Settings
    {
        get => settings;
        set
        {
            if (settings is not null) settings.PropertyChanged -= OnSettingsPropertyChanged;
            settings = value;
            settings.PropertyChanged += OnSettingsPropertyChanged;
        }
    }

    internal IPlayerSettings Preferences { get; set; } = null!;

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.CustomVisualiserColours) or nameof(SettingsViewModel.VisualiserColourSource))
            RebuildCustomColourSwatches();
    }

    internal void SetInitializing(bool value) => initializing = value;

    internal void SyncFromState()
    {
        initializing = true;
        try
        {
            ComboBoxTagHelper.SelectByTag(ThemeCombo, Preferences.Theme.ToString(), selectFirstWhenMissing: true);
            AdaptiveThemeToggle.IsOn = Preferences.AdaptiveAppTheme;
            var accentSetting = Preferences.AccentColour;
            var accentTag = accentSetting switch
            {
                PlayerSettings.AccentColourAdaptive => "Adaptive",
                PlayerSettings.AccentColourAlbumArt => "AlbumArt",
                "" or PlayerSettings.AccentColourSystem => "System",
                _ => "Custom",
            };
            ComboBoxTagHelper.SelectByTag(AccentColourCombo, accentTag, selectFirstWhenMissing: true);
            UpdateAccentColourUi(accentSetting);
            ComboBoxTagHelper.SelectByTag(WindowBackgroundCombo, Preferences.HubMaterial, selectFirstWhenMissing: true);
            AcrylicOpacitySlider.Value = Preferences.AcrylicOpacity;
            UpdateAcrylicOpacityVisibility();
            WindowGlazeToggle.IsOn = Preferences.WindowGlazeEnabled;
            ShowControlsWhenPausedToggle.IsOn = Preferences.ControlsShowWhenPaused;
            ComboBoxTagHelper.SelectByTag(DismissControlsCombo, Preferences.ControlsDismissSeconds.ToString(), selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(VisualisationCombo, ViewModel.Visualisation.ToString(), selectFirstWhenMissing: true);
            VisualiserModeToggle.IsOn = ViewModel.VisualiserMode;
            ComboBoxTagHelper.SelectByTag(VisualiserColourSourceCombo, Preferences.VisualiserColourSource, selectFirstWhenMissing: true);
            RebuildCustomColourSwatches();
            SyncSidebarToggles();
            RefreshNowPlayingSettings();
            ViewModel.TransportLayoutChanged -= OnTransportLayoutChanged;
            ViewModel.TransportLayoutChanged += OnTransportLayoutChanged;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnTransportLayoutChanged(object? sender, EventArgs e) => RefreshNowPlayingSettings();

    private bool syncingSidebar;

    private void SyncSidebarToggles()
    {
        syncingSidebar = true;
        try
        {
            SyncSidebarTogglesCore();
        }
        finally
        {
            syncingSidebar = false;
        }
    }

    private void SyncSidebarTogglesCore()
    {
        var layout = Preferences.SidebarLayout;
        SetSidebarSection(layout, SidebarLayout.SectionGeneral, SidebarGeneralToggle, SidebarGeneralExpander, null,
            (SidebarHomeToggle, SidebarHomeCard, "home"),
            (SidebarPlaylistsToggle, SidebarPlaylistsCard, "playlists"),
            (SidebarDevicesToggle, SidebarDevicesCard, "devices"),
            (SidebarNetworkToggle, SidebarNetworkCard, "network"),
            (SidebarAudioCdToggle, SidebarAudioCdCard, "cd"),
            (SidebarSearchToggle, SidebarSearchCard, "search"));
        SidebarDevicesCard.Visibility = ExtensionRegistry.HasDevices.ToVisibility();
        SetSidebarSection(layout, SidebarLayout.SectionMusic, SidebarMusicToggle, SidebarMusicExpander, SidebarMusicHeaderToggle,
            (SidebarExploreToggle, SidebarExploreCard, "explore"),
            (SidebarSongsToggle, SidebarSongsCard, "songs"),
            (SidebarAlbumsToggle, SidebarAlbumsCard, "albums"),
            (SidebarArtistsToggle, SidebarArtistsCard, "artists"));
        SetSidebarSection(layout, SidebarLayout.SectionVideos, SidebarVideosToggle, SidebarVideosExpander, SidebarVideosHeaderToggle,
            (SidebarAllVideosToggle, SidebarAllVideosCard, "videos"));
    }

    private static void SetSidebarSection(
        List<SidebarSection> layout, string sectionId, ToggleSwitch sectionToggle, SettingsExpander expander,
        ToggleSwitch? headerToggle, params (ToggleSwitch Toggle, SettingsCard Card, string ItemId)[] items)
    {
        var section = layout.First(s => s.Id == sectionId);
        sectionToggle.IsOn = section.Visible;
        if (headerToggle is not null) headerToggle.IsOn = section.ShowHeader;
        foreach (var (toggle, card, itemId) in items)
        {
            var entry = section.Items.First(i => i.Id == itemId);
            toggle.IsOn = entry.Visible;
            card.IsEnabled = section.Visible;
        }
    }

    private void OnSidebarSectionToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var sectionId = toggle == SidebarGeneralToggle ? SidebarLayout.SectionGeneral
            : toggle == SidebarMusicToggle ? SidebarLayout.SectionMusic
            : SidebarLayout.SectionVideos;
        var layout = Preferences.SidebarLayout;
        layout.First(s => s.Id == sectionId).Visible = toggle.IsOn;
        Preferences.SidebarLayout = layout;
        SyncSidebarToggles();
    }

    private void OnSidebarHeaderToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var sectionId = toggle == SidebarMusicHeaderToggle ? SidebarLayout.SectionMusic : SidebarLayout.SectionVideos;
        var layout = Preferences.SidebarLayout;
        layout.First(s => s.Id == sectionId).ShowHeader = toggle.IsOn;
        Preferences.SidebarLayout = layout;
    }

    private void OnSidebarItemToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var layout = Preferences.SidebarLayout;
        var entry = layout.SelectMany(s => s.Items).FirstOrDefault(i => ItemToggle(i.Id) == toggle);
        if (entry is null) return;
        entry.Visible = toggle.IsOn;
        Preferences.SidebarLayout = layout;
    }

    private ToggleSwitch? ItemToggle(string itemId) => itemId switch
    {
        "home" => SidebarHomeToggle,
        "playlists" => SidebarPlaylistsToggle,
        "devices" => SidebarDevicesToggle,
        "network" => SidebarNetworkToggle,
        "cd" => SidebarAudioCdToggle,
        "search" => SidebarSearchToggle,
        "explore" => SidebarExploreToggle,
        "songs" => SidebarSongsToggle,
        "albums" => SidebarAlbumsToggle,
        "artists" => SidebarArtistsToggle,
        "videos" => SidebarAllVideosToggle,
        _ => null,
    };

    // One drag-enabled grid per section. The grids only show the layout; every move goes through the view model.
    private void InitializeNowPlayingSettings()
    {
        var grids = new Dictionary<TransportSection, GridView>
        {
            [TransportSection.Left] = LeftLayoutGrid,
            [TransportSection.Center] = CentreLayoutGrid,
            [TransportSection.Right] = RightLayoutGrid,
            [TransportSection.Overflow] = OverflowLayoutGrid
        };
        foreach (var (section, grid) in grids)
        {
            var items = new ObservableCollection<TransportChip>();
            layoutItems[section] = items;
            grid.ItemsSource = items;
            grid.SizeChanged += (_, _) => StretchChips(grid);
            grid.DragItemsStarting += (_, args) =>
            {
                draggedLayoutControl = ((TransportChip)args.Items[0]).Control;
                args.Data.RequestedOperation = DataPackageOperation.Move;
            };
            grid.DragItemsCompleted += (_, _) => draggedLayoutControl = null;
            grid.DragOver += (_, args) => args.AcceptedOperation = DataPackageOperation.Move;
            grid.Drop += (_, args) =>
            {
                if (draggedLayoutControl is not { } control) return;
                ViewModel.MoveTransportItem(control, section, InsertIndex(grid, control, args.GetPosition(grid)));
                args.Handled = true;
            };
        }
        PresetPicker.ItemsSource = Enum.GetValues<TransportLayoutPreset>();
    }

    private const double MinChipWidth = 112;

    // Spreads a row's chips across its full width, in as many columns as fit the minimum chip width.
    private static void StretchChips(GridView grid)
    {
        if (grid.ItemsPanelRoot is not ItemsWrapGrid wrap || grid.ActualWidth <= 0) return;
        var columns = Math.Max(1, Math.Floor(grid.ActualWidth / MinChipWidth));
        wrap.ItemWidth = grid.ActualWidth / columns;
    }

    private void RefreshNowPlayingSettings()
    {
        foreach (var (section, items) in layoutItems)
        {
            items.Clear();
            foreach (var control in ViewModel.TransportLayout.Items(section))
                if (control != TransportControl.Time || !ViewModel.TimeOnSeekBar) items.Add(TransportChip.For(control));
        }
        PresetPicker.SelectedItem = ViewModel.TransportPreset;
        TimeOnSeekBarCheck.IsOn = ViewModel.TimeOnSeekBar;
        ShuffleRepeatInQueueCheck.IsOn = ViewModel.ShuffleRepeatInQueue;
    }

    // The position, among the other chips in reading order, that the pointer is in front of.
    private static int InsertIndex(GridView grid, TransportControl dragged, Windows.Foundation.Point pointer)
    {
        var index = 0;
        for (var i = 0; i < grid.Items.Count; i++)
        {
            if (((TransportChip)grid.Items[i]).Control == dragged) continue;
            if (grid.ContainerFromIndex(i) is not FrameworkElement chip) continue;
            var centre = chip.TransformToVisual(grid).TransformPoint(new Windows.Foundation.Point(chip.ActualWidth / 2, chip.ActualHeight / 2));
            var sameRow = Math.Abs(pointer.Y - centre.Y) <= chip.ActualHeight / 2;
            if (pointer.Y < centre.Y - chip.ActualHeight / 2 || (sameRow && pointer.X < centre.X)) return index;
            index++;
        }
        return index;
    }

    private void OnPresetPickerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetPicker.SelectedItem is TransportLayoutPreset preset) ViewModel.SelectTransportPreset(preset);
    }

    private void OnTimeOnSeekBarClick(object sender, RoutedEventArgs e) =>
        ViewModel.SetTimeOnSeekBar(TimeOnSeekBarCheck.IsOn);

    private void OnShuffleRepeatInQueueClick(object sender, RoutedEventArgs e) =>
        ViewModel.SetShuffleRepeatInQueue(ShuffleRepeatInQueueCheck.IsOn);

    // Shows the visualiser's controls only when the visualiser extension is installed.
    internal void ApplyComponentStates(bool visualiserInstalled)
    {
        VisualiserSection.IsEnabled = visualiserInstalled;
        VisualiserSection.Opacity = visualiserInstalled ? 1 : 0.4;
    }

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || ThemeCombo.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse<ElementTheme>(tag, out var theme)) return;
        Preferences.Theme = theme;
        ThemeChanged?.Invoke(theme);
    }

    internal event Action<ElementTheme>? ThemeChanged;

    private string customAccentHex = PlayerSettings.DefaultCustomColour;

    private void UpdateAccentColourUi(string savedSetting)
    {
        var isCustom = !string.IsNullOrEmpty(savedSetting) &&
                       !string.Equals(savedSetting, PlayerSettings.AccentColourAdaptive, StringComparison.Ordinal) &&
                       !string.Equals(savedSetting, PlayerSettings.AccentColourAlbumArt, StringComparison.Ordinal) &&
                       !string.Equals(savedSetting, PlayerSettings.AccentColourSystem, StringComparison.Ordinal);
        if (isCustom) customAccentHex = savedSetting;

        var wasInitializing = initializing;
        initializing = true;
        try
        {
            CustomAccentColourButton.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            CustomAccentColourButton.SelectedColor = SubtitleStyling.ParseColour(customAccentHex);
        }
        finally
        {
            initializing = wasInitializing;
        }
        ToolTipService.SetToolTip(CustomAccentColourButton, Strings.Get("Settings_CustomAccentColour.Header"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CustomAccentColourButton, Strings.Get("Settings_CustomAccentColour.Header"));
    }

    private void WireColorPickerButtons()
    {
        CustomAccentColourButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, OnCustomAccentColorChanged);
    }

    private void OnAccentColourSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || AccentColourCombo.SelectedItem is not ComboBoxItem item) return;
        var next = item.Tag?.ToString() switch
        {
            "Custom" => customAccentHex,
            "Adaptive" => PlayerSettings.AccentColourAdaptive,
            "AlbumArt" => PlayerSettings.AccentColourAlbumArt,
            _ => PlayerSettings.AccentColourSystem,
        };
        Preferences.AccentColour = next;
        UpdateAccentColourUi(next);
    }

    private void OnCustomAccentColorChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (initializing) return;
        var c = CustomAccentColourButton.SelectedColor;
        var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if (string.Equals(customAccentHex, hex, StringComparison.OrdinalIgnoreCase)) return;
        customAccentHex = hex;
        Preferences.AccentColour = hex;
    }

    private void OnWindowBackgroundSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || WindowBackgroundCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (string.IsNullOrEmpty(tag)) return;
        Preferences.HubMaterial = tag;
        UpdateAcrylicOpacityVisibility();
    }

    private void UpdateAcrylicOpacityVisibility() =>
        AcrylicOpacityCard.Visibility = Preferences.HubMaterial == "Acrylic" ? Visibility.Visible : Visibility.Collapsed;

    private void OnAcrylicOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (initializing) return;
        Preferences.AcrylicOpacity = (int)Math.Round(e.NewValue);
    }

    private void OnWindowGlazeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.WindowGlazeEnabled = WindowGlazeToggle.IsOn;
    }

    private void OnShowControlsWhenPausedToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ControlsShowWhenPaused = ShowControlsWhenPausedToggle.IsOn;
        ViewModel.NotifyControlsVisibilityChanged();
    }

    private void OnDismissControlsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || DismissControlsCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out var seconds))
        {
            Preferences.ControlsDismissSeconds = seconds;
            ViewModel.NotifyControlsVisibilityChanged();
        }
    }

    private void OnCustomiseControlsClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, ShowCustomiseControlsAsync);

    private async Task ShowCustomiseControlsAsync()
    {
        CustomiseControlsDialog.XamlRoot = XamlRoot;
        await CustomiseControlsDialog.ShowAsync();
    }

    private void OnVisualisationSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.Run(ChangeVisualisationFromSelectionAsync);

    private Task ChangeVisualisationFromSelectionAsync()
    {
        if (initializing || VisualisationCombo.SelectedItem is not ComboBoxItem item) return Task.CompletedTask;
        var tag = item.Tag?.ToString();
        return string.IsNullOrEmpty(tag) ? Task.CompletedTask : ViewModel.ChangeVisualisationCommand.ExecuteAsync(tag);
    }

    private void OnVisualiserModeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        ViewModel.VisualiserMode = VisualiserModeToggle.IsOn;
    }

    private void OnAdaptiveThemeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AdaptiveAppTheme = AdaptiveThemeToggle.IsOn;
    }

    private void OnVisualiserColourSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || VisualiserColourSourceCombo.SelectedItem is not ComboBoxItem item) return;
        Settings.VisualiserColourSource = item.Tag?.ToString() ?? "AlbumArt";
    }

    private void OnAddCustomColourClick(object sender, RoutedEventArgs e) => Settings.AddCustomColourCommand.Execute(null);

    internal void RebuildCustomColourSwatches()
    {
        CustomColourSwatches.Children.Clear();
        var colours = Settings.CustomVisualiserColours;
        CustomColoursCard.Visibility = Settings.IsCustomColourSource.ToVisibility();
        AddCustomColourButton.IsEnabled = Settings.CanAddCustomColour;
        for (var i = 0; i < colours.Count; i++)
        {
            var index = i;
            var swatch = new ColorPickerButton
            {
                Padding = new Thickness(0),
                Width = 36,
                Height = 36,
                SelectedColor = SubtitleStyling.ParseColour(colours[i]),
            };
            swatch.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) =>
            {
                if (initializing) return;
                var c = swatch.SelectedColor;
                Settings.SetCustomColour(index, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
            });

            var removeItem = new MenuFlyoutItem { Text = "Remove", Icon = MenuIcons.Create(Icons.Delete), IsEnabled = Settings.CanRemoveCustomColour };
            removeItem.Click += (_, _) => Settings.RemoveCustomColourCommand.Execute(index);
            swatch.ContextFlyout = new MenuFlyout { Items = { removeItem } };

            var remove = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, -6, -6, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                IsEnabled = Settings.CanRemoveCustomColour,
            };
            remove.Click += (_, _) => Settings.RemoveCustomColourCommand.Execute(index);

            var cell = new Grid { Width = 36, Height = 36 };
            cell.Children.Add(swatch);
            cell.Children.Add(remove);
            CustomColourSwatches.Children.Add(cell);
        }
    }

}
