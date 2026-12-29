using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

// Builds the transport buttons from TransportControlCatalog and sizes them from TransportMetrics.
public sealed partial class PlaybackTransport
{
    private const string ButtonStyleKey = "PlayerControlButtonStyle";
    private const string ToggleButtonStyleKey = "PlayerControlToggleButtonStyle";
    private const string PrimaryStyleKey = "AccentButtonStyle";

    private Button PreviousButtonForGesture => (Button)slots[TransportControl.Previous].Element;

    private Button NextButtonForGesture => (Button)slots[TransportControl.Next].Element;

    private TransportMetrics Metrics => Mode == TransportMode.Mini ? TransportMetrics.Mini : TransportMetrics.Full;

    private void BuildControls()
    {
        foreach (var definition in TransportControlCatalog.Definitions)
            slots[definition.Control] = CreateSlot(definition);

        playButton = (Button)slots[TransportControl.Play].Element;
        PlayButtonBounce.Apply(playButton);

        volumeButton = (Button)slots[TransportControl.Volume].Element;
        volumeButton.Content = null;
        deviceIcon = new FontIcon { Visibility = Visibility.Collapsed };
        volumeButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DeviceSpacing, Children = { deviceIcon, slots[TransportControl.Volume].Icon } };
        chaptersButton = (Button)slots[TransportControl.Chapters].Element;
        videoFitButton = (ToggleButton)slots[TransportControl.Fit].Element;
        settingsButton = (ToggleButton)slots[TransportControl.Settings].Element;
        tracksButton = (Button)slots[TransportControl.Tracks].Element;
        qualityButton = (Button)slots[TransportControl.Quality].Element;

        slots[TransportControl.Queue].Element.Click += OnQueueButtonClick;
        slots[TransportControl.Lyrics].Element.Click += OnLyricsButtonClick;
        slots[TransportControl.Lyrics].Element.ContextFlyout = LyricsFontMenu.Create();
        slots[TransportControl.Share].Element.Click += OnShareButtonClick;
        slots[TransportControl.Open].Element.Click += OnOpenButtonClick;
        settingsButton.Click += OnSettingsPanelButtonClick;
        videoFitButton.Click += OnVideoFitClick;
        videoFitButton.RightTapped += OnVideoFitRightTapped;
        videoFitButton.Holding += OnVideoFitHolding;

        optionsIcon = new FontIcon { Glyph = "\uE712" };
        optionsButton = new Button { Style = StyleFor(ButtonStyleKey), Content = optionsIcon, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(optionsButton, Strings.Get("Transport_NowPlayingOptions.AutomationProperties.Name"));
        ToolTipService.SetToolTip(optionsButton, Strings.Get("Transport_NowPlayingOptions.ToolTipService.ToolTip"));
    }

    private static TransportControlSlot CreateSlot(TransportControlDefinition definition)
    {
        ButtonBase element = definition.Kind switch
        {
            TransportButtonKind.Primary => new Button { Style = StyleFor(PrimaryStyleKey) },
            TransportButtonKind.Toggle => new ToggleButton { Style = StyleFor(ToggleButtonStyleKey) },
            _ => new Button { Style = StyleFor(ButtonStyleKey) }
        };
        element.VerticalAlignment = VerticalAlignment.Center;
        element.Padding = new Thickness(0);

        switch (definition.Content)
        {
            case TransportContentKind.Time or TransportContentKind.Quality:
            {
                var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                element.Content = text;
                return new TransportControlSlot { Definition = definition, Element = element, Text = text };
            }
            case TransportContentKind.Seek:
            {
                var forward = definition.Control == TransportControl.SkipForward;
                var seekIcon = new SeekIcon
                {
                    Forward = forward,
                    Seconds = forward ? PlayerSettingsStore.DefaultSeekForwardSeconds : PlayerSettingsStore.DefaultSeekBackSeconds
                };
                element.Content = seekIcon;
                return new TransportControlSlot { Definition = definition, Element = element, SeekIcon = seekIcon };
            }
            case TransportContentKind.SlashedGlyph:
            {
                var icon = CreateIcon(definition);
                // Drawn corner to corner of the icon, so it scales with the icon size.
                var slash = new Line
                {
                    X1 = 0, Y1 = 1, X2 = 1, Y2 = 0,
                    Stretch = Stretch.Fill,
                    StrokeThickness = 1.8,
                    Visibility = Visibility.Collapsed
                };
                UpdateStroke(slash);
                slash.Loaded += (_, _) => UpdateStroke(slash);
                var host = new Grid { Children = { icon, slash } };
                element.Content = host;
                return new TransportControlSlot { Definition = definition, Element = element, Icon = icon, IconHost = host, Slash = slash };
            }
            default:
            {
                var icon = CreateIcon(definition);
                element.Content = icon;
                return new TransportControlSlot { Definition = definition, Element = element, Icon = icon };
            }
        }
    }

    private static FontIcon CreateIcon(TransportControlDefinition definition) => new()
    {
        FontFamily = IconFont(definition.MediaFont),
        Glyph = definition.Glyph ?? "",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static void UpdateSlot(TransportControlSlot slot, PlayerViewModel model)
    {
        var definition = slot.Definition;
        slot.Element.IsEnabled = definition.Enabled?.Invoke(model) ?? true;
        if (slot.Element is ToggleButton toggle && definition.Checked is not null)
            toggle.IsChecked = definition.Checked(model);
        if (definition.Command?.Invoke(model) is { } command && !ReferenceEquals(slot.ShownCommand, command))
            slot.Element.Command = slot.ShownCommand = command;

        var label = definition.DynamicLabel?.Invoke(model)
            ?? (definition.LabelKey is null ? null : Strings.Get(definition.LabelKey));
        if (label is { Length: > 0 } && label != slot.ShownLabel)
        {
            slot.ShownLabel = label;
            AutomationProperties.SetName(slot.Element, label);
            var tooltip = definition.DynamicLabel is not null ? label : ToolTipLabel(definition.LabelKey!);
            ToolTipService.SetToolTip(slot.Element, tooltip);
        }

        if (slot.Icon is not null)
        {
            var glyph = definition.DynamicGlyph?.Invoke(model) ?? definition.Glyph;
            if (!string.IsNullOrEmpty(glyph) && glyph != slot.ShownGlyph) slot.Icon.Glyph = slot.ShownGlyph = glyph;
        }
        slot.IsHeldOnBar = definition.Pinned?.Invoke(model) == true;
        if (slot.SeekIcon is not null)
            slot.SeekIcon.Seconds = slot.Control == TransportControl.SkipForward ? model.SeekForwardSeconds : model.SeekBackSeconds;
        if (slot.Text is not null) slot.Text.Text = slot.Control == TransportControl.Quality ? model.QualityText : model.Elapsed;
        if (slot.Slash is not null)
        {
            var off = slot.Control == TransportControl.Shuffle ? model.ShowShuffleOffSlash : model.ShowRepeatOffSlash;
            slot.Slash.Visibility = off.ToVisibility();
        }
    }

    private static string ToolTipLabel(string labelKey) =>
        labelKey.EndsWith(".AutomationProperties.Name", StringComparison.Ordinal)
            ? Strings.Get(labelKey[..^".AutomationProperties.Name".Length] + ".ToolTipService.ToolTip")
            : Strings.Get(labelKey);

    private void UpdateSlotStates(PlayerViewModel model)
    {
        foreach (var slot in slots.Values) UpdateSlot(slot, model);
        ShowDevice(model);
        SyncChaptersFlyout(model);
    }

    private const double DeviceSpacing = 8;

    // The device that a Spotify song plays on, beside the volume. In the accent colour when that is another one.
    private void ShowDevice(PlayerViewModel model)
    {
        var metrics = Metrics;
        deviceIcon.Visibility = model.IsOnSpotify.ToVisibility();
        deviceIcon.FontSize = metrics.IconSize;
        if (deviceIcon.Glyph != model.DeviceGlyph) deviceIcon.Glyph = model.DeviceGlyph;
        var isElsewhere = model.OtherDevice is not null;
        // A style follows the theme, which a brush that is looked up once does not.
        if (isElsewhere != deviceIcon.Style is not null) deviceIcon.Style = isElsewhere ? StyleFor("AccentIconStyle") : null;
        volumeButton.Width = metrics.ButtonSize + (model.IsOnSpotify ? metrics.IconSize + DeviceSpacing : 0);
    }

    // Applies the mode's metrics. Every control but play gets the same button size, icon size and corners.
    private void ApplyMetrics()
    {
        var metrics = Metrics;
        TransportRow.ColumnSpacing = metrics.ColumnSpacing;
        foreach (var panel in sections.Values) panel.Spacing = metrics.ItemSpacing;
        foreach (var slot in slots.Values) ApplySlotMetrics(slot, metrics);
        SizeButton(optionsButton, metrics.ButtonSize, metrics.ButtonCornerRadius);
        optionsIcon.FontSize = metrics.IconSize;
    }

    private static void ApplySlotMetrics(TransportControlSlot slot, TransportMetrics metrics)
    {
        var element = slot.Element;
        switch (slot.Definition)
        {
            case { Kind: TransportButtonKind.Primary }:
                SizeButton(element, metrics.PlaySize, metrics.PlayCornerRadius);
                if (slot.Icon is not null) slot.Icon.FontSize = metrics.PlayIconSize;
                break;
            case { Content: TransportContentKind.Time or TransportContentKind.Quality }:
                // These are text, so they size to its content at the shared height.
                element.Width = double.NaN;
                element.MinWidth = 0;
                element.Height = metrics.ButtonSize;
                element.CornerRadius = new CornerRadius(metrics.ButtonCornerRadius);
                element.Padding = metrics.TimePadding;
                slot.Text!.FontSize = metrics.TimeFontSize;
                break;
            default:
                SizeButton(element, metrics.ButtonSize, metrics.ButtonCornerRadius);
                if (slot.Icon is not null) slot.Icon.FontSize = metrics.IconSize;
                if (slot.IconHost is not null) slot.IconHost.Width = slot.IconHost.Height = metrics.IconSize + 4;
                if (slot.SeekIcon is not null) slot.SeekIcon.Size = metrics.IconSize;
                break;
        }
    }

    private static void SizeButton(Control button, double size, double cornerRadius)
    {
        button.Width = size;
        button.Height = size;
        button.MinWidth = size;
        button.Margin = new Thickness(0);
        button.CornerRadius = new CornerRadius(cornerRadius);
    }

    private void BuildFlyouts()
    {
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(6, 6, 6, 6)));
        presenterStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));

        var audioStyle = new Style(typeof(FlyoutPresenter));
        audioStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(12)));
        audioStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));
        audioStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 360.0));
        // It can be taller than a compact overlay, so it may reach over the edges of the window.
        volumeFlyout = new Flyout { Content = audioPanel = new AudioPanel(), FlyoutPresenterStyle = audioStyle, ShouldConstrainToRootBounds = false };
        volumeFlyout.Closed += (_, _) => audioPanel.Stop();
        volumeButton.Flyout = volumeFlyout;

        var chaptersHeader = new TextBlock { Text = Strings.Get("Player_Chapters_Header.Text"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(12, 4, 12, 4) };
        chaptersList = new ListView
        {
            MaxHeight = 320,
            MinWidth = 260,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            ItemTemplate = CreateChapterTemplate()
        };
        chaptersList.ItemClick += OnChapterClick;
        var chaptersGrid = new Grid { RowSpacing = 4 };
        chaptersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chaptersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(chaptersHeader, 0);
        Grid.SetRow(chaptersList, 1);
        chaptersGrid.Children.Add(chaptersHeader);
        chaptersGrid.Children.Add(chaptersList);
        // It can be taller than a compact overlay, so it may reach over the edges of the window.
        chaptersFlyout = new Flyout { Content = chaptersGrid, FlyoutPresenterStyle = presenterStyle, ShouldConstrainToRootBounds = false };
        chaptersButton.Flyout = chaptersFlyout;
    }

    private static DataTemplate CreateChapterTemplate()
    {
        const string template = """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid Padding="4,2" RowSpacing="2">
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto" />
                        <RowDefinition Height="Auto" />
                    </Grid.RowDefinitions>
                    <TextBlock Text="{Binding Title}" TextTrimming="CharacterEllipsis" />
                    <TextBlock Grid.Row="1" Text="{Binding TimeRange}" FontSize="12" Opacity="0.7" />
                </Grid>
            </DataTemplate>
            """;
        return (DataTemplate)XamlReader.Load(template);
    }

    private void SyncChaptersFlyout(PlayerViewModel model)
    {
        if (!ReferenceEquals(chaptersList.ItemsSource, model.Chapters))
            chaptersList.ItemsSource = model.Chapters;
        if (!ReferenceEquals(chaptersList.SelectedItem, model.CurrentChapter))
            chaptersList.SelectedItem = model.CurrentChapter;
    }

    private static Style StyleFor(string key)
    {
        if (FindStyle(Application.Current.Resources, key) is { } style) return style;
        throw new InvalidOperationException($"Missing style resource '{key}'.");
    }

    private static Style? FindStyle(ResourceDictionary resources, string key)
    {
        if (resources.TryGetValue(key, out var value) && value is Style style) return style;
        foreach (var merged in resources.MergedDictionaries)
        {
            if (FindStyle(merged, key) is { } found) return found;
        }
        foreach (var theme in resources.ThemeDictionaries.Values)
            if (theme is ResourceDictionary dictionary && FindStyle(dictionary, key) is { } found) return found;
        return null;
    }

    private static FontFamily IconFont(bool mediaFont) => mediaFont
        ? (FontFamily)Application.Current.Resources["MediaPlayerIcons"]
        : new FontFamily(TransportControlCatalog.SegoeIcons);

    /// <summary>Takes the colours of the theme now showing, for what cannot use a theme resource.</summary>
    internal void RefreshTheme()
    {
        foreach (var slot in slots.Values)
            if (slot.Slash is { } slash) UpdateStroke(slash);
    }

    private static void UpdateStroke(Line line)
    {
        if (LibraryHubController.ThemeBrush(line.ActualTheme, "TextFillColorSecondaryBrush") is { } value)
            line.Stroke = value;
    }
}
