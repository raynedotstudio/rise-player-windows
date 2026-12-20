using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

public sealed partial class PlaybackTransport
{
    private Button PreviousButtonForGesture => (Button)slots[TransportControl.Previous].Element;

    private Button NextButtonForGesture => (Button)slots[TransportControl.Next].Element;

    private void BuildControls()
    {
        foreach (var definition in TransportControlCatalog.Definitions)
            slots[definition.Control] = CreateSlot(definition);

        playButton = (Button)slots[TransportControl.Play].Element;
        playScale = new ScaleTransform();
        playButton.RenderTransform = playScale;
        playButton.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        playButton.PointerEntered += OnPlayPauseHoverChanged;
        playButton.PointerExited += OnPlayPauseHoverChanged;
        playButton.PointerCanceled += OnPlayPauseHoverChanged;

        volumeButton = (AppBarButton)slots[TransportControl.Volume].Element;
        chaptersButton = (Button)slots[TransportControl.Chapters].Element;
        videoFitButton = (ToggleButton)slots[TransportControl.Fit].Element;
        settingsButton = (AppBarToggleButton)slots[TransportControl.Settings].Element;
        tracksButton = (AppBarButton)slots[TransportControl.Tracks].Element;

        ((AppBarToggleButton)slots[TransportControl.Queue].Element).Click += OnQueueButtonClick;
        settingsButton.Click += OnSettingsPanelButtonClick;
        ((AppBarToggleButton)slots[TransportControl.Lyrics].Element).Click += OnLyricsButtonClick;
        ((AppBarToggleButton)slots[TransportControl.Lyrics].Element).ContextFlyout = LyricsFontMenu.Create();
        ((AppBarButton)slots[TransportControl.Share].Element).Click += OnShareButtonClick;
        ((AppBarButton)slots[TransportControl.Cast].Element).Click += OnCastButtonClick;
        ((AppBarButton)slots[TransportControl.Open].Element).Click += OnOpenButtonClick;
        videoFitButton.Click += OnVideoFitClick;
        videoFitButton.RightTapped += OnVideoFitRightTapped;
        videoFitButton.Holding += OnVideoFitHolding;

        optionsButton = new AppBarButton
        {
            Style = StyleFor("SecondaryControlButtonStyle"),
            IsCompact = true,
            Content = new FontIcon { Glyph = "\uE712" },
            VerticalAlignment = VerticalAlignment.Center
        };
        var optionsLabel = Strings.Get("Transport_NowPlayingOptions.AutomationProperties.Name");
        AutomationProperties.SetName(optionsButton, optionsLabel);
        ToolTipService.SetToolTip(optionsButton, Strings.Get("Transport_NowPlayingOptions.ToolTipService.ToolTip"));
    }

    private TransportControlSlot CreateSlot(TransportControlDefinition definition)
    {
        FrameworkElement element;
        FontIcon? icon = null;
        SeekIcon? seekIcon = null;
        TextBlock? text = null;
        Line? strikeLine = null;

        if (definition.Kind == TransportControlElementKind.AppBarToggleButton)
        {
            var toggle = new AppBarToggleButton { IsCompact = true, Style = StyleFor("SecondaryControlToggleButtonStyle") };
            element = toggle;
        }
        else if (definition.Kind == TransportControlElementKind.AppBarButton)
        {
            var button = new AppBarButton { IsCompact = true, Style = StyleFor("SecondaryControlButtonStyle") };
            element = button;
        }
        else
        {
            var button = new Button { Style = StyleFor(definition.Kind == TransportControlElementKind.AccentButton ? "AccentButtonStyle" : "PlayerControlButtonStyle") };
            element = button;
        }

        if (definition.Control == TransportControl.Time)
        {
            text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            ((Button)element).Content = text;
        }
        else if (definition.Control is TransportControl.Shuffle or TransportControl.Repeat)
        {
            var grid = new Grid { Width = 24, Height = 24 };
            var iconFont = new FontFamily(TransportControlCatalog.SegoeIcons);
            icon = new FontIcon
            {
                FontFamily = iconFont,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Glyph = definition.StaticGlyph ?? ""
            };
            strikeLine = new Line
            {
                X1 = 3, Y1 = 21, X2 = 21, Y2 = 3,
                StrokeThickness = 1.8,
                Visibility = Visibility.Collapsed
            };
            ApplySecondaryStrokeBrush(strikeLine);
            grid.Children.Add(icon);
            grid.Children.Add(strikeLine);
            if (element is ContentControl contentControl) contentControl.Content = grid;
        }
        else if (definition.Control is TransportControl.SkipBack or TransportControl.SkipForward)
        {
            var forward = definition.Control == TransportControl.SkipForward;
            seekIcon = new SeekIcon
            {
                Forward = forward,
                Seconds = forward ? PlayerSettings.DefaultSeekForwardSeconds : PlayerSettings.DefaultSeekBackSeconds,
                Size = 16
            };
            if (element is ContentControl contentControl) contentControl.Content = seekIcon;
        }
        else
        {
            icon = new FontIcon
            {
                FontFamily = IconFont(definition.MediaIcon),
                Glyph = definition.StaticGlyph ?? ""
            };
            if (element is ContentControl contentControl) contentControl.Content = icon;
        }

        var slot = new TransportControlSlot
        {
            Control = definition.Control,
            Element = element,
            Icon = icon,
            SeekIcon = seekIcon,
            Text = text,
            StrikeLine = strikeLine,
            Update = _ => { }
        };
        slot = new TransportControlSlot
        {
            Control = definition.Control,
            Element = element,
            Icon = icon,
            SeekIcon = seekIcon,
            Text = text,
            StrikeLine = strikeLine,
            Update = model => UpdateSlot(slot, definition, model)
        };
        return slot;
    }

    private static void UpdateSlot(TransportControlSlot slot, TransportControlDefinition definition, PlayerViewModel? model)
    {
        if (model is null) return;
        if (slot.Element is Control control) control.IsEnabled = definition.Enabled?.Invoke(model) ?? true;
        if (slot.Element is ToggleButton toggle && definition.Checked is not null)
            toggle.IsChecked = definition.Checked(model);
        if (definition.Command is not null && slot.Element is ButtonBase buttonBase)
            buttonBase.Command = definition.Command(model);

        var label = definition.DynamicLabel?.Invoke(model)
            ?? (definition.LabelKey is null ? null : Strings.Get(definition.LabelKey));
        if (definition.Control == TransportControl.Time)
        {
            AutomationProperties.SetName(slot.Element, "Toggle elapsed or remaining time");
        }
        else if (label is { Length: > 0 })
        {
            AutomationProperties.SetName(slot.Element, label);
            var tooltip = definition.DynamicLabel is not null ? label : ToolTipLabel(definition.LabelKey!);
            ToolTipService.SetToolTip(slot.Element, tooltip);
        }

        if (slot.Icon is not null)
        {
            var glyph = definition.DynamicGlyph?.Invoke(model) ?? definition.StaticGlyph;
            if (!string.IsNullOrEmpty(glyph)) slot.Icon.Glyph = glyph;
        }
        if (slot.SeekIcon is not null)
        {
            slot.SeekIcon.Seconds = definition.Control == TransportControl.SkipForward
                ? model.SeekForwardSeconds
                : model.SeekBackSeconds;
        }
        if (slot.Text is not null) slot.Text.Text = model.Elapsed;
        if (slot.StrikeLine is not null)
        {
            var show = definition.Control == TransportControl.Shuffle ? model.ShowShuffleOffSlash : model.ShowRepeatOffSlash;
            slot.StrikeLine.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static string ToolTipLabel(string labelKey) =>
        labelKey.EndsWith(".AutomationProperties.Name", StringComparison.Ordinal)
            ? Strings.Get(labelKey[..^".AutomationProperties.Name".Length] + ".ToolTipService.ToolTip")
            : Strings.Get(labelKey);

    private void UpdateSlotStates(PlayerViewModel model)
    {
        foreach (var slot in slots.Values) slot.Update(model);
        SyncVolumeFlyout(model);
        SyncChaptersFlyout(model);
    }

    private void ApplySlotMode(TransportControlSlot slot, bool mini)
    {
        var definition = Array.Find(TransportControlCatalog.Definitions, item => item.Control == slot.Control)!;
        switch (definition.Kind)
        {
            case TransportControlElementKind.AccentButton:
                slot.Element.Style = StyleFor(mini ? "SmallPlayerButtonStyle" : "AccentButtonStyle");
                slot.Element.Width = mini ? 36 : 56;
                slot.Element.Height = mini ? 36 : 56;
                slot.Element.Margin = mini ? new Thickness(4, 0, 0, 0) : new Thickness(0, 0, 4, 0);
                if (slot.Element is Button accent) accent.Padding = new Thickness(0, 0, 0, 0);
                if (slot.Element is Control accentControl) accentControl.CornerRadius = new CornerRadius(mini ? 6 : 28);
                if (slot.Icon is not null) slot.Icon.FontSize = mini ? 16 : 22;
                break;
            case TransportControlElementKind.Button:
                slot.Element.Style = StyleFor(slot.Control == TransportControl.Time
                    ? "PlayerControlButtonStyle"
                    : mini ? "SmallPlayerButtonStyle" : "PlayerControlButtonStyle");
                ApplyButtonMode(slot, mini);
                break;
            default:
                var toggle = definition.Kind == TransportControlElementKind.AppBarToggleButton;
                slot.Element.Style = StyleFor(mini
                    ? (toggle ? "SmallSecondaryControlToggleButtonStyle" : "SmallSecondaryControlButtonStyle")
                    : (toggle ? "SecondaryControlToggleButtonStyle" : "SecondaryControlButtonStyle"));
                slot.Element.Width = mini ? 36 : 40;
                slot.Element.Height = mini ? 36 : 40;
                slot.Element.Margin = mini ? new Thickness(0, 0, 0, 0) : new Thickness(0, 0, 4, 0);
                if (slot.Icon is not null) slot.Icon.FontSize = 16;
                break;
        }
    }

    private static void ApplyButtonMode(TransportControlSlot slot, bool mini)
    {
        var element = slot.Element;
        switch (slot.Control)
        {
            case TransportControl.SkipBack:
            case TransportControl.SkipForward:
            case TransportControl.Chapters:
                element.Width = mini ? 36 : 40;
                element.Height = mini ? 36 : 40;
                if (element is Control control) control.CornerRadius = new CornerRadius(mini ? 6 : 20);
                element.Margin = new Thickness(0, 0, 4, 0);
                if (slot.Icon is not null) slot.Icon.FontSize = 16;
                if (slot.SeekIcon is not null) slot.SeekIcon.Size = 16;
                break;
            case TransportControl.Previous:
                element.Width = mini ? 36 : 48;
                element.Height = mini ? 36 : 48;
                if (element is Control previous) previous.CornerRadius = new CornerRadius(mini ? 6 : 24);
                element.Margin = new Thickness(0, 0, 0, 0);
                if (slot.Icon is not null) slot.Icon.FontSize = mini ? 14 : 18;
                break;
            case TransportControl.Next:
                element.Width = mini ? 36 : 48;
                element.Height = mini ? 36 : 48;
                if (element is Control next) next.CornerRadius = new CornerRadius(mini ? 6 : 24);
                element.Margin = new Thickness(0, 0, 4, 0);
                if (slot.Icon is not null) slot.Icon.FontSize = mini ? 14 : 18;
                break;
            case TransportControl.Time:
                element.Width = double.NaN;
                element.Height = double.NaN;
                element.Margin = mini ? new Thickness(4, 0, 0, 0) : new Thickness(8, 0, 0, 0);
                if (element is Button time) time.Padding = mini ? new Thickness(0, 0, 0, 0) : new Thickness(6, 2, 6, 2);
                if (slot.Text is not null) slot.Text.FontSize = mini ? CaptionFontSize() : 14;
                break;
        }
    }

    private static double CaptionFontSize()
    {
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockFontSize", out var value))
        {
            return value switch
            {
                double d => d,
                float f => f,
                _ => 12
            };
        }
        return 12;
    }

    private void BuildFlyouts()
    {
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(6, 6, 6, 6)));
        presenterStyle.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));

        volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(volumeSlider, "Volume");
        volumeSlider.ValueChanged += (_, args) =>
        {
            if (syncingVolume || ViewModel is null) return;
            ViewModel.Volume = (int)Math.Round(args.NewValue);
        };
        muteIcon = new FontIcon { Glyph = "\uE995" };
        muteButton = new Button
        {
            Padding = new Thickness(0, 0, 0, 0),
            Width = 36,
            Height = 36,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0, 0, 0, 0),
            Content = muteIcon
        };
        muteButton.Click += (_, _) => ViewModel?.ToggleMuteCommand.Execute(null);
        volumeValue = new TextBlock { MinWidth = 28, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var volumeGrid = new Grid { Width = 248, ColumnSpacing = 12 };
        volumeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volumeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volumeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(muteButton, 0);
        Grid.SetColumn(volumeSlider, 1);
        Grid.SetColumn(volumeValue, 2);
        volumeGrid.Children.Add(muteButton);
        volumeGrid.Children.Add(volumeSlider);
        volumeGrid.Children.Add(volumeValue);
        volumeFlyout = new Flyout { Content = volumeGrid, FlyoutPresenterStyle = presenterStyle };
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
        chaptersFlyout = new Flyout { Content = chaptersGrid, FlyoutPresenterStyle = presenterStyle };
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

    private void SyncVolumeFlyout(PlayerViewModel model)
    {
        syncingVolume = true;
        try
        {
            volumeSlider.Maximum = model.MaxVolume;
            volumeSlider.Value = model.Volume;
            volumeValue.Text = model.Volume.ToString();
            muteIcon.Glyph = model.MuteGlyph;
            AutomationProperties.SetName(muteButton, model.MuteText);
            ToolTipService.SetToolTip(muteButton, model.MuteText);
            muteButton.IsEnabled = model.CanMute;
        }
        finally
        {
            syncingVolume = false;
        }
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

    private static FontFamily IconFont(bool mediaIcon) => mediaIcon
        ? (FontFamily)Application.Current.Resources["MediaPlayerIcons"]
        : new FontFamily(TransportControlCatalog.SegoeIcons);

    private static void ApplySecondaryStrokeBrush(Line line)
    {
        void UpdateStroke()
        {
            if (LibraryHubController.ThemeBrush(line.ActualTheme, "TextFillColorSecondaryBrush") is { } value)
                line.Stroke = value;
        }

        UpdateStroke();
        line.Loaded += (_, _) => UpdateStroke();
        line.ActualThemeChanged += (_, _) => UpdateStroke();
    }
}
