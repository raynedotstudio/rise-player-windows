using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Settings for lyrics and subtitles: where they come from and how they look.</summary>
public sealed partial class SettingsTextPage : UserControl
{
    private static readonly (string Name, string Hex)[] SubtitleColours =
    [
        ("White", "#FFFFFF"),
        ("Yellow", "#FFFF00"),
        ("Black", "#000000"),
        ("Grey", "#808080"),
        ("Red", "#FF0000"),
        ("Blue", "#0000FF"),
    ];

    private bool initializing;
    private bool syncingLyricsFonts;
    private Brush? accentPreviewBackground;

    public SettingsTextPage()
    {
        InitializeComponent();
        SubtitleTextColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleTextColourCombo, SubtitleTextColourPickButton));
        SubtitleOutlineColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleOutlineColourCombo, SubtitleOutlineColourPickButton));
        SubtitleBackgroundColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleBackgroundColourCombo, SubtitleBackgroundColourPickButton));
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
    }

    private void ApplyResponsiveWidths(double width)
    {
        ResponsiveWidth.SetMinimum(SubtitleFontCombo, 200, width);
        ResponsiveWidth.SetMinimum(SubtitleTextColourCombo, 140, width);
        ResponsiveWidth.SetMinimum(SubtitleOutlineColourCombo, 140, width);
        ResponsiveWidth.SetMinimum(SubtitleBackgroundColourCombo, 140, width);
        ResponsiveWidth.SetMinimum(LyricsFontCombo, 180, width);
        ResponsiveWidth.SetMinimum(LyricsFontWeightCombo, 180, width);
        ResponsiveWidth.SetMinimum(LyricsAlignmentCombo, 140, width);
        ResponsiveWidth.Set(SubtitleSizeSlider, 160, width);
        ResponsiveWidth.Set(SubtitleShadowSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBackgroundOpacitySlider, 200, width);
        ResponsiveWidth.Set(SubtitlePaddingSlider, 200, width);
        ResponsiveWidth.Set(SubtitleCornerRadiusSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBlurSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBottomMarginSlider, 200, width);
        ResponsiveWidth.Set(LyricsFontSizeSlider, 180, width);
        ResponsiveWidth.Set(LyricsLineSpacingSlider, 180, width);
        ResponsiveWidth.Set(LyricsSyncOffsetSlider, 180, width);
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    public LyricsSettingsViewModel Lyrics { get; } = new();

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void SyncFromState()
    {
        initializing = true;
        try
        {
            EmbedExternalSubtitlesToggle.IsOn = Settings.EmbedExternalSubtitles;
            SyncSubtitleControls(Settings.SubtitleStyle);
        }
        finally
        {
            initializing = false;
        }
        RefreshLyricsExtensionState();
    }

    // Re-reads the lyrics extension's state, so the section greys out or comes back after it is removed or installed.
    internal void RefreshLyricsExtensionState()
    {
        LyricsSection.Opacity = Lyrics.IsExtensionLoaded ? 1 : 0.5;
        LyricsSection.IsHitTestVisible = Lyrics.IsExtensionLoaded;
        _ = ErrorDialog.Guard(XamlRoot, LoadLyricsAppearanceAsync);
    }

    private void OnManageLyricsProvidersClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, async () =>
        {
            LyricsProvidersDialog.XamlRoot = XamlRoot;
            await LyricsProvidersDialog.ShowAsync();
        });

    private void OnEmbedExternalSubtitlesToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Settings.EmbedExternalSubtitles = EmbedExternalSubtitlesToggle.IsOn;
    }

    private void OnSubtitleColorPicked(ComboBox combo, ColorPickerButton picker)
    {
        if (initializing) return;
        var c = picker.SelectedColor;
        var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var wasInitializing = initializing;
        initializing = true;
        try { FillColourCombo(combo, hex); }
        finally { initializing = wasInitializing; }
        SaveSubtitleFromControls();
    }

    // Subtitle font and colour controls must be filled before any change event can save the style.
    private void SyncSubtitleControls(PlayerSettings.SubtitleStyle style)
    {
        SubtitleSizeSlider.Value = style.FontSize;
        SubtitleShadowSlider.Value = style.ShadowDepth;
        SubtitleBackgroundOpacitySlider.Value = style.BackgroundOpacity;
        SubtitleBottomMarginSlider.Value = style.BottomMargin;
        SubtitlePaddingSlider.Value = style.Padding;
        SubtitleCornerRadiusSlider.Value = style.CornerRadius;
        SubtitleBlurSlider.Value = style.BlurRadius;
        FillFontCombo(style.FontFamily);
        SubtitleOutlineToggle.IsOn = style.Outline;
        SubtitleBackgroundToggle.IsOn = style.Background;
        UpdateSubtitleDependentControls();
        FillColourCombo(SubtitleTextColourCombo, style.TextColour);
        FillColourCombo(SubtitleOutlineColourCombo, style.OutlineColour);
        FillColourCombo(SubtitleBackgroundColourCombo, style.BackgroundColour);
        SubtitleTextColourPickButton.SelectedColor = SubtitleStyling.ParseColour(style.TextColour);
        SubtitleOutlineColourPickButton.SelectedColor = SubtitleStyling.ParseColour(style.OutlineColour);
        SubtitleBackgroundColourPickButton.SelectedColor = SubtitleStyling.ParseColour(style.BackgroundColour);
        RefreshSubtitlePreview(style);
    }

    // Outline and background options only apply while their toggle is on.
    private void UpdateSubtitleDependentControls()
    {
        SubtitleOutlineColourCombo.IsEnabled = SubtitleOutlineToggle.IsOn;
        SubtitleOutlineColourPickButton.IsEnabled = SubtitleOutlineToggle.IsOn;
        SubtitleBackgroundColourCombo.IsEnabled = SubtitleBackgroundToggle.IsOn;
        SubtitleBackgroundColourPickButton.IsEnabled = SubtitleBackgroundToggle.IsOn;
        SubtitleBackgroundOpacitySlider.IsEnabled = SubtitleBackgroundToggle.IsOn;
    }

    // Font names come from the installed-font registry table; the empty entry means the default font.
    private void FillFontCombo(string selected)
    {
        SubtitleFontCombo.Items.Clear();
        SubtitleFontCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("Settings_SubtitleFont_Default.Text"), Tag = "" });
        foreach (var family in InstalledFontFamilies())
            SubtitleFontCombo.Items.Add(new ComboBoxItem { Content = family, Tag = family });
        var index = 0;
        for (var i = 0; i < SubtitleFontCombo.Items.Count; i++)
        {
            if (string.Equals((SubtitleFontCombo.Items[i] as ComboBoxItem)?.Tag?.ToString(), selected, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        SubtitleFontCombo.SelectedIndex = index;
    }

    private static IEnumerable<string> InstalledFontFamilies()
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            using var fonts = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (fonts is null) return names;
            foreach (var value in fonts.GetValueNames())
            {
                // Entries look like "Segoe UI Bold (TrueType)"; keep the family part only.
                var name = value;
                var open = name.IndexOf(" (", StringComparison.Ordinal);
                if (open > 0) name = name[..open];
                foreach (var style in new[] { " Bold", " Italic", " Light", " Semibold", " Black" })
                    if (name.EndsWith(style, StringComparison.Ordinal)) name = name[..^style.Length];
                if (name.Length > 0) names.Add(name);
            }
        }
        catch { }
        return names;
    }

    private static void FillColourCombo(ComboBox combo, string hex)
    {
        combo.Items.Clear();
        foreach (var (name, value) in SubtitleColours) combo.Items.Add(new ComboBoxItem { Content = name, Tag = value });
        // Custom colours chosen with the picker aren't in the preset list; show them as their hex value.
        if (!SubtitleColours.Any(c => string.Equals(c.Hex, hex, StringComparison.OrdinalIgnoreCase)))
            combo.Items.Add(new ComboBoxItem { Content = hex, Tag = hex });
        ComboBoxTagHelper.SelectByTag(combo, hex);
    }

    private void OnSubtitleStyleChanged(object sender, RangeBaseValueChangedEventArgs e) => SaveSubtitleFromControls();

    private void OnSubtitleStyleToggled(object sender, RoutedEventArgs e)
    {
        UpdateSubtitleDependentControls();
        SaveSubtitleFromControls();
    }

    private void OnSubtitleStyleComboChanged(object sender, SelectionChangedEventArgs e) => SaveSubtitleFromControls();

    private void SaveSubtitleFromControls()
    {
        if (initializing || ViewModel is null) return;
        var style = BuildSubtitleStyle();
        if (style is null) return;
        Settings.SubtitleStyle = style;
        RefreshSubtitlePreview(style);
    }

    private PlayerSettings.SubtitleStyle? BuildSubtitleStyle()
    {
        var text = SubtitleTextColourCombo?.SelectedItem as ComboBoxItem;
        var outline = SubtitleOutlineColourCombo?.SelectedItem as ComboBoxItem;
        var background = SubtitleBackgroundColourCombo?.SelectedItem as ComboBoxItem;
        if (text is null || outline is null || background is null || SubtitleSizeSlider is null) return null;
        return new PlayerSettings.SubtitleStyle(
            FontSize: (int)SubtitleSizeSlider.Value,
            TextColour: (string)text.Tag,
            Outline: SubtitleOutlineToggle.IsOn,
            OutlineColour: (string)outline.Tag,
            OutlineSize: PlayerSettings.SubtitleStyle.Default.OutlineSize,
            ShadowDepth: (int)SubtitleShadowSlider.Value,
            Background: SubtitleBackgroundToggle.IsOn,
            BackgroundColour: (string)background.Tag,
            BackgroundOpacity: (int)SubtitleBackgroundOpacitySlider.Value,
            BottomMargin: (int)SubtitleBottomMarginSlider.Value,
            Padding: (int)SubtitlePaddingSlider.Value,
            CornerRadius: (int)SubtitleCornerRadiusSlider.Value,
            BlurRadius: (int)SubtitleBlurSlider.Value,
            FontFamily: (SubtitleFontCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty);
    }

    // Switches the preview backdrop between the accent colour and the sample picture. Preview only; it isn't saved.
    private void OnSubtitlePreviewBackgroundChanged(object sender, SelectionChangedEventArgs e)
    {
        // Fires while the XAML is still loading (SelectedIndex="0"), before later elements are assigned.
        if (SubtitlePreviewHost is null) return;
        var showPicture = SubtitlePreviewBackgroundSegments.SelectedItem is SegmentedItem { Tag: "Picture" };
        accentPreviewBackground ??= SubtitlePreviewHost.Background;
        SubtitlePreviewHost.Background = showPicture
            ? new ImageBrush { ImageSource = new BitmapImage(new Uri("ms-appx:///Assets/App/SubtitlesBG.jpg")), Stretch = Stretch.UniformToFill }
            : accentPreviewBackground;
    }

    // Mirrors PlayerPage.ApplySubtitleOverlayStyle so the preview matches the rendered overlay.
    private void RefreshSubtitlePreview(PlayerSettings.SubtitleStyle style)
    {
        if (SubtitlePreviewText is null) return;
        SubtitleStyling.ApplyText(SubtitlePreviewText, SubtitlePreviewShadow, SubtitlePreviewShadowOffset, style);
        SubtitleStyling.ApplyDropShadow(SubtitlePreviewText, style);
        SubtitlePreviewBox.Padding = new Thickness(style.Padding);
        SubtitlePreviewBox.CornerRadius = new CornerRadius(style.CornerRadius);
        SubtitlePreviewBox.Background = SubtitleStyling.BoxBackground(style);
    }

    internal async Task ResetLyricsFromDefaultsAsync()
    {
        await Lyrics.ResetAsync();
        await LoadLyricsFontControlsAsync();
    }

    private async Task LoadLyricsAppearanceAsync()
    {
        await Lyrics.LoadAsync();
        await LoadLyricsFontControlsAsync();
    }

    private async Task LoadLyricsFontControlsAsync()
    {
        if (!Lyrics.IsExtensionLoaded) return;
        var info = await Lyrics.LoadFontsAsync(Lyrics.FontFamily);

        syncingLyricsFonts = true;
        try
        {
            LyricsFontCombo.Items.Clear();
            var defaultItem = new ComboBoxItem { Content = "Default", Tag = "" };
            LyricsFontCombo.Items.Add(defaultItem);
            if (string.IsNullOrEmpty(Lyrics.FontFamily)) LyricsFontCombo.SelectedItem = defaultItem;

            foreach (var family in info.Families)
            {
                var item = new ComboBoxItem { Content = family, Tag = family, FontFamily = new FontFamily(family) };
                LyricsFontCombo.Items.Add(item);
                if (string.Equals(Lyrics.FontFamily, family, StringComparison.OrdinalIgnoreCase))
                    LyricsFontCombo.SelectedItem = item;
            }

            PopulateLyricsWeights(info.Weights, Lyrics.FontWeight);
        }
        finally
        {
            syncingLyricsFonts = false;
        }
    }

    private void PopulateLyricsWeights(IReadOnlyList<string> weights, string desiredWeight)
    {
        LyricsFontWeightCombo.Items.Clear();
        ComboBoxItem? match = null;
        foreach (var weight in weights)
        {
            var item = new ComboBoxItem { Content = weight, Tag = weight };
            LyricsFontWeightCombo.Items.Add(item);
            if (string.Equals(weight, desiredWeight, StringComparison.OrdinalIgnoreCase))
                match = item;
        }
        LyricsFontWeightCombo.SelectedItem = match ?? (LyricsFontWeightCombo.Items.Count > 0 ? LyricsFontWeightCombo.Items[0] : null);
    }

    private async void OnLyricsFontSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingLyricsFonts || LyricsFontCombo.SelectedItem is not ComboBoxItem item) return;
        var family = item.Tag?.ToString() ?? "";
        Lyrics.FontFamily = family;

        var info = await Lyrics.LoadFontsAsync(family);
        syncingLyricsFonts = true;
        try
        {
            PopulateLyricsWeights(info.Weights, Lyrics.FontWeight);
            if (LyricsFontWeightCombo.SelectedItem is ComboBoxItem weightItem &&
                weightItem.Tag?.ToString() is { Length: > 0 } selectedWeight &&
                !string.Equals(selectedWeight, Lyrics.FontWeight, StringComparison.OrdinalIgnoreCase))
            {
                Lyrics.FontWeight = selectedWeight;
            }
        }
        finally
        {
            syncingLyricsFonts = false;
        }
    }

    private void OnLyricsFontWeightSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingLyricsFonts || LyricsFontWeightCombo.SelectedItem is not ComboBoxItem item) return;
        var weight = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(weight)) Lyrics.FontWeight = weight;
    }
}
