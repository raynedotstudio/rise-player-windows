using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using CommunityToolkit.WinUI.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

public sealed partial class SettingsPersonalisePage : UserControl
{
    private bool initializing;

    public SettingsPersonalisePage()
    {
        InitializeComponent();
        WireColorPickerButtons();
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
    }

    // Shrinks fixed-width controls on narrow sidebars so no setting is ever clipped.
    private void ApplyResponsiveWidths(double width)
    {
        if (width <= 0) return;
        ResponsiveWidth.SetMinimum(ThemeCombo, 180, width);
        ResponsiveWidth.SetMinimum(AppFontCombo, 180, width);
        ResponsiveWidth.SetMinimum(AccentColourCombo, 180, width);
        ResponsiveWidth.SetMinimum(WindowBackgroundCombo, 180, width);
        ResponsiveWidth.SetMinimum(VisualisationCombo, 180, width);
        ResponsiveWidth.SetMinimum(VisualiserColourSourceCombo, 180, width);
        ResponsiveWidth.SetMinimum(DismissControlsCombo, 180, width);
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
                PlayerSettingsStore.AccentColourAdaptive => "Adaptive",
                PlayerSettingsStore.AccentColourAlbumArt => "AlbumArt",
                "" or PlayerSettingsStore.AccentColourSystem => "System",
                _ => "Custom",
            };
            ComboBoxTagHelper.SelectByTag(AccentColourCombo, accentTag, selectFirstWhenMissing: true);
            UpdateAccentColourUi(accentSetting);
            ComboBoxTagHelper.SelectByTag(WindowBackgroundCombo, Preferences.HubMaterial, selectFirstWhenMissing: true);
            AcrylicOpacitySlider.Value = Preferences.AcrylicOpacity;
            UpdateAcrylicOpacityVisibility();
            FillFonts();
            ShowControlsWhenPausedToggle.IsOn = Preferences.ControlsShowWhenPaused;
            ComboBoxTagHelper.SelectByTag(DismissControlsCombo, Preferences.ControlsDismissSeconds.ToString(), selectFirstWhenMissing: true);
            ShowVisualisation();
            VisualiserModeToggle.IsOn = ViewModel.VisualiserMode;
            ComboBoxTagHelper.SelectByTag(VisualiserColourSourceCombo, Preferences.VisualiserColourSource, selectFirstWhenMissing: true);
            RebuildCustomColourSwatches();
            SyncSidebarToggles();
            FillFonts();
        }
        finally
        {
            initializing = false;
        }
    }

    // What the tag of a preset starts with, before its id.
    private const string PresetTag = "Preset:";

    private VisualiserPreset[] shownPresets = [];

    private void ShowVisualisation()
    {
        ViewModel.RefreshVisualiserPresets();
        if (!ReferenceEquals(shownPresets, ViewModel.VisualiserPresets)) ShowVisualiserPresets();
        ComboBoxTagHelper.SelectByTag(VisualisationCombo, ViewModel.CurrentVisualiserPreset is { } preset ? PresetTag + preset : ViewModel.Visualisation.ToString(), selectFirstWhenMissing: true);
    }

    // Files may have come to the presets' folder while this page was open.
    private void OnVisualisationOpened(object? sender, object e)
    {
        initializing = true;
        try { ShowVisualisation(); }
        finally { initializing = false; }
    }

    // The listener's presets are choices as well.
    private void ShowVisualiserPresets()
    {
        shownPresets = ViewModel.VisualiserPresets;
        for (var i = VisualisationCombo.Items.Count - 1; i >= 0; i--)
            if (VisualisationCombo.Items[i] is ComboBoxItem { Tag: string tag } && tag.StartsWith(PresetTag, StringComparison.Ordinal))
                VisualisationCombo.Items.RemoveAt(i);
        foreach (var preset in shownPresets)
            VisualisationCombo.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = PresetTag + preset.Id });
    }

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
            (SidebarDvdToggle, SidebarDvdCard, "dvd"),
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
        "dvd" => SidebarDvdToggle,
        "search" => SidebarSearchToggle,
        "explore" => SidebarExploreToggle,
        "songs" => SidebarSongsToggle,
        "albums" => SidebarAlbumsToggle,
        "artists" => SidebarArtistsToggle,
        "videos" => SidebarAllVideosToggle,
        _ => null,
    };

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

    private string customAccentHex = PlayerSettingsStore.DefaultCustomColour;

    private void UpdateAccentColourUi(string savedSetting)
    {
        var isCustom = !string.IsNullOrEmpty(savedSetting) &&
                       !string.Equals(savedSetting, PlayerSettingsStore.AccentColourAdaptive, StringComparison.Ordinal) &&
                       !string.Equals(savedSetting, PlayerSettingsStore.AccentColourAlbumArt, StringComparison.Ordinal) &&
                       !string.Equals(savedSetting, PlayerSettingsStore.AccentColourSystem, StringComparison.Ordinal);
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
            "Adaptive" => PlayerSettingsStore.AccentColourAdaptive,
            "AlbumArt" => PlayerSettingsStore.AccentColourAlbumArt,
            _ => PlayerSettingsStore.AccentColourSystem,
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

    // Every installed font is only listed once the list is opened, as there can be hundreds.
    private void FillFonts()
    {
        var chosen = PlayerSettingsStore.Instance.Choice(SettingKey.AppFont);
        if (AppFontCombo.Items.Count == 0)
        {
            AppFontCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("Settings_AppFont_Default.Text"), Tag = "" });
            if (chosen.Length > 0) AppFontCombo.Items.Add(new ComboBoxItem { Content = chosen, Tag = chosen });
            AppFontCombo.DropDownOpened += OnAppFontsOpened;
        }
        ComboBoxTagHelper.SelectByTag(AppFontCombo, chosen, selectFirstWhenMissing: true);
    }

    private void OnAppFontsOpened(object? sender, object e)
    {
        AppFontCombo.DropDownOpened -= OnAppFontsOpened;
        var listed = AppFontCombo.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string).ToHashSet();
        foreach (var family in SettingsTextPage.InstalledFontFamilies())
            if (!listed.Contains(family)) AppFontCombo.Items.Add(new ComboBoxItem { Content = family, Tag = family });
    }

    // The font is part of every control's style, which is read once.
    private void OnAppFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || AppFontCombo.SelectedItem is not ComboBoxItem { Tag: string family }) return;
        PlayerSettingsStore.Instance.Put(SettingKey.AppFont, family);
        ViewModel.RequestRestart(Strings.Get("Settings_AppFont_Restart.Text"));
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
        _ = ErrorDialog.Guard(XamlRoot, async () => await new CustomiseControlsDialog(ViewModel) { XamlRoot = XamlRoot }.ShowInAppThemeAsync());

    private void OnVisualisationSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.Run(ChangeVisualisationFromSelectionAsync);

    private Task ChangeVisualisationFromSelectionAsync()
    {
        if (initializing || VisualisationCombo.SelectedItem is not ComboBoxItem item) return Task.CompletedTask;
        var tag = item.Tag?.ToString();
        if (tag?.StartsWith(PresetTag, StringComparison.Ordinal) == true)
            return ViewModel.ChooseVisualiserPresetCommand.ExecuteAsync(tag[PresetTag.Length..]);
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
