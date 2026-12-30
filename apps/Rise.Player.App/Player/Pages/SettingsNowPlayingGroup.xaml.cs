using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>How the playing song, the visualiser and the controls over them look.</summary>
public sealed partial class SettingsNowPlayingGroup : UserControl, ISettingsPart
{
    // What the tag of a preset starts with, before its id.
    private const string PresetTag = "Preset:";

    private bool initializing;
    private VisualiserPreset[] shownPresets = [];

    public SettingsNowPlayingGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            ResponsiveWidth.SetMinimum(VisualisationCombo, 180, e.NewSize.Width);
            ResponsiveWidth.SetMinimum(VisualiserColourSourceCombo, 180, e.NewSize.Width);
            ResponsiveWidth.SetMinimum(DismissControlsCombo, 180, e.NewSize.Width);
        };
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

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            ShowControlsWhenPausedToggle.IsOn = Preferences.ControlsShowWhenPaused;
            ComboBoxTagHelper.SelectByTag(DismissControlsCombo, Preferences.ControlsDismissSeconds.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
            ShowVisualisation();
            VisualiserModeToggle.IsOn = ViewModel.VisualiserMode;
            ComboBoxTagHelper.SelectByTag(VisualiserColourSourceCombo, Preferences.VisualiserColourSource, selectFirstWhenMissing: true);
            RebuildCustomColourSwatches();
            ShowVisualiserInstalled();
        }
        finally
        {
            initializing = false;
        }
    }

    // The visualiser's settings do nothing without its extension.
    private void ShowVisualiserInstalled()
    {
        var installed = ViewModel.VisualiserExtensionLoaded;
        foreach (var card in VisualiserSection.Children.OfType<Control>()) card.IsEnabled = installed;
    }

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
