using System;
using System.Linq;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Whether the visualiser is shown, which one, and what it looks like.</summary>
public sealed partial class SettingsVisualiserGroup : UserControl, ISettingsPart
{
    private bool initializing;

    /// <summary>Turns the visualiser on and off. The dialog has it next to its title.</summary>
    internal ToggleSwitch VisualiserModeToggle { get; } = new() { OnContent = "", OffContent = "", MinWidth = 0 };

    public SettingsVisualiserGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ResponsiveWidth.SetMinimum(VisualiserColourSourceCombo, 180, e.NewSize.Width);
        VisualiserModeToggle.Toggled += OnVisualiserModeToggled;
        AutomationProperties.SetName(VisualiserModeToggle, Strings.Get("Settings_ShowVisualiser"));
        ToolTipService.SetToolTip(VisualiserModeToggle, Strings.Get("Settings_ShowVisualiser"));
        Loaded += (_, _) => ViewModel.PropertyChanged += OnPlayerChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnPlayerChanged;
    }

    public PlayerViewModel ViewModel
    {
        get => Picker.ViewModel;
        set => Picker.ViewModel = value;
    }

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

    // Choosing a visualiser turns it on.
    private void OnPlayerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.VisualiserMode)) VisualiserModeToggle.IsOn = ViewModel.VisualiserMode;
    }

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
            // It can also have been changed in the dialog that the player's menu opens.
            Settings.Load();
            Picker.Sync();
            VisualiserModeToggle.IsOn = ViewModel.VisualiserMode;
            ComboBoxTagHelper.SelectByTag(VisualiserColourSourceCombo, Settings.VisualiserColourSource, selectFirstWhenMissing: true);
            RebuildCustomColourSwatches();
            // None of this does anything without the visualiser's extension.
            foreach (var part in Parts.Children.OfType<Control>().Append(VisualiserModeToggle)) part.IsEnabled = ViewModel.VisualiserExtensionLoaded;
        }
        finally
        {
            initializing = false;
        }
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
