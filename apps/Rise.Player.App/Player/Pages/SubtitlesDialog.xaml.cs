using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>One of the dialog's tabs: a group of settings.</summary>
public sealed class SubtitlesTabItem(string label, string glyph, FrameworkElement settings)
{
    public string Label { get; } = label;

    public string Glyph { get; } = glyph;

    internal FrameworkElement Settings { get; } = settings;

    // What a screen reader reads out for the tab.
    public override string ToString() => Label;
}

/// <summary>
/// Changes how subtitles look: a preview of a line, a tab for each group of settings and the settings in it. Each change
/// is saved, and shown on the video, as it is made.
/// </summary>
public sealed partial class SubtitlesDialog : ContentDialog
{
    private const double MaxLayoutWidth = 640;
    private const double MaxLayoutHeight = 720;
    // Below this the settings need the preview's room.
    private const double PreviewMinHeight = 520;

    private static readonly (string Name, string Hex)[] SubtitleColours =
    [
        ("White", "#FFFFFF"),
        ("Yellow", "#FFFF00"),
        ("Black", "#000000"),
        ("Grey", "#808080"),
        ("Red", "#FF0000"),
        ("Blue", "#0000FF"),
    ];

    private readonly SettingsViewModel settings;
    // The controls report changes while they are being made and filled in, which are not the user's.
    private bool initializing = true;
    private Brush? accentPreviewBackground;

    internal SubtitlesDialog(SettingsViewModel settings, Func<Task> reset)
    {
        this.settings = settings;
        InitializeComponent();
        TabItems =
        [
            new(Strings.Get("Settings_SubtitleText.Header"), "\uE8D2", TextSettings),
            new(Strings.Get("Settings_SubtitleBackgroundGroup.Header"), "\uE81E", BackgroundSettings),
            new(Strings.Get("Settings_SubtitlePosition.Header"), "\uE8A0", PositionSettings),
        ];
        Bindings.Update();
        new ScrollEdge(ScrolledAway, ScrollEdgePlace.Panel).Follow(SettingsScroll);

        var title = Strings.Get("Settings_Subtitles.Header");
        TitleText.Text = title;
        ResetPrompt.Attach(ResetButton, title, async () =>
        {
            await reset();
            initializing = true;
            try { SyncSubtitleControls(this.settings.SubtitleStyle); }
            finally { initializing = false; }
        });
        AutomationProperties.SetName(this, title);
        SetName(CloseButton, Strings.Get("Common_Close"));
        SetName(SubtitlePreviewAccentSegment, Strings.Get("Subtitles_PreviewAccent"));
        SetName(SubtitlePreviewPictureSegment, Strings.Get("Subtitles_PreviewPicture"));

        SyncSubtitleControls(settings.SubtitleStyle);
        SubtitleTextColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleTextColourCombo, SubtitleTextColourPickButton));
        SubtitleOutlineColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleOutlineColourCombo, SubtitleOutlineColourPickButton));
        SubtitleBackgroundColourPickButton.RegisterPropertyChangedCallback(ColorPickerButton.SelectedColorProperty, (_, _) => OnSubtitleColorPicked(SubtitleBackgroundColourCombo, SubtitleBackgroundColourPickButton));
        initializing = false;
        Tabs.SelectedIndex = 0;

        Layout.SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
        Opened += OnOpened;
        Closed += OnClosed;
    }

    public SubtitlesTabItem[] TabItems { get; } = [];

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        XamlRoot.Changed += OnWindowChanged;
        FitToWindow();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => XamlRoot.Changed -= OnWindowChanged;

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    // One size for every tab, so the dialog does not jump as they are changed.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 272, MaxLayoutWidth);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 96, 320, MaxLayoutHeight);
        PreviewCard.Visibility = (Layout.Height >= PreviewMinHeight).ToVisibility();
    }

    private void ApplyResponsiveWidths(double width)
    {
        ResponsiveWidth.SetMinimum(SubtitleFontCombo, 200, width);
        ResponsiveWidth.SetMinimum(SubtitleTextColourCombo, 140, width);
        ResponsiveWidth.SetMinimum(SubtitleOutlineColourCombo, 140, width);
        ResponsiveWidth.SetMinimum(SubtitleBackgroundColourCombo, 140, width);
        ResponsiveWidth.Set(SubtitleSizeSlider, 160, width);
        ResponsiveWidth.Set(SubtitleShadowSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBackgroundOpacitySlider, 200, width);
        ResponsiveWidth.Set(SubtitlePaddingSlider, 200, width);
        ResponsiveWidth.Set(SubtitleCornerRadiusSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBlurSlider, 200, width);
        ResponsiveWidth.Set(SubtitleBottomMarginSlider, 200, width);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is not SubtitlesTabItem chosen) return;
        foreach (var tab in TabItems) tab.Settings.Visibility = (tab == chosen).ToVisibility();
        SettingsScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private static void SetName(FrameworkElement element, string name)
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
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
    private void SyncSubtitleControls(SubtitleStyle style)
    {
        SubtitleSizeSlider.Value = style.FontSize;
        SubtitleShadowSlider.Value = style.ShadowDepth;
        SubtitleBackgroundOpacitySlider.Value = style.BackgroundOpacity;
        SubtitleBottomMarginSlider.Value = style.BottomMargin;
        SubtitlePaddingSlider.Value = style.Padding;
        SubtitleCornerRadiusSlider.Value = style.CornerRadius;
        SubtitleBlurSlider.Value = style.BlurRadius;
        FontPicker.Fill(SubtitleFontCombo, Strings.Get("Settings_SubtitleFont_Default.Text"), FontPicker.InstalledFamilies(), style.FontFamily);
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
        if (initializing) return;
        var style = BuildSubtitleStyle();
        if (style is null) return;
        settings.SubtitleStyle = style;
        RefreshSubtitlePreview(style);
    }

    private SubtitleStyle? BuildSubtitleStyle()
    {
        var text = SubtitleTextColourCombo?.SelectedItem as ComboBoxItem;
        var outline = SubtitleOutlineColourCombo?.SelectedItem as ComboBoxItem;
        var background = SubtitleBackgroundColourCombo?.SelectedItem as ComboBoxItem;
        if (text is null || outline is null || background is null || SubtitleSizeSlider is null) return null;
        return new SubtitleStyle(
            FontSize: (int)SubtitleSizeSlider.Value,
            TextColour: (string)text.Tag,
            Outline: SubtitleOutlineToggle.IsOn,
            OutlineColour: (string)outline.Tag,
            OutlineSize: SubtitleStyle.Default.OutlineSize,
            ShadowDepth: (int)SubtitleShadowSlider.Value,
            Background: SubtitleBackgroundToggle.IsOn,
            BackgroundColour: (string)background.Tag,
            BackgroundOpacity: (int)SubtitleBackgroundOpacitySlider.Value,
            BottomMargin: (int)SubtitleBottomMarginSlider.Value,
            Padding: (int)SubtitlePaddingSlider.Value,
            CornerRadius: (int)SubtitleCornerRadiusSlider.Value,
            BlurRadius: (int)SubtitleBlurSlider.Value,
            FontFamily: FontPicker.ChosenFamily(SubtitleFontCombo) ?? string.Empty);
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
    private void RefreshSubtitlePreview(SubtitleStyle style)
    {
        if (SubtitlePreviewText is null) return;
        SubtitleStyling.ApplyText(SubtitlePreviewText, SubtitlePreviewShadow, SubtitlePreviewShadowOffset, style);
        SubtitleStyling.ApplyDropShadow(SubtitlePreviewText, style);
        SubtitlePreviewBox.Padding = new Thickness(style.Padding);
        SubtitlePreviewBox.CornerRadius = new CornerRadius(style.CornerRadius);
        SubtitlePreviewBox.Background = SubtitleStyling.BoxBackground(style);
    }
}
