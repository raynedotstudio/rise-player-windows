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
using Rise.App.Player.Controls;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>How the app looks. What there is more of is behind a card that opens it.</summary>
public sealed partial class SettingsAppearancePage : UserControl
{
    private bool initializing;

    public SettingsAppearancePage()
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
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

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
        }
        finally
        {
            initializing = false;
        }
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

    private void FillFonts()
    {
        var chosen = PlayerSettingsStore.Instance.Choice(SettingKey.AppFont);
        var families = FontPicker.InstalledFamilies();
        // One that has since been uninstalled stays listed, or the box would claim the default.
        if (chosen.Length > 0 && !families.Contains(chosen, StringComparer.OrdinalIgnoreCase)) families = families.Prepend(chosen);
        FontPicker.Fill(AppFontCombo, Strings.Get("Settings_AppFont_Default.Text"), families, chosen);
    }

    // The font is part of every control's style, which is read once.
    private void OnAppFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || FontPicker.ChosenFamily(AppFontCombo) is not { } family || family == PlayerSettingsStore.Instance.Choice(SettingKey.AppFont)) return;
        PlayerSettingsStore.Instance.Put(SettingKey.AppFont, family);
        ViewModel.RequestRestart(Strings.Get("Settings_AppFont_Restart.Text"));
    }

    private void OnAdaptiveThemeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AdaptiveAppTheme = AdaptiveThemeToggle.IsOn;
    }
}
