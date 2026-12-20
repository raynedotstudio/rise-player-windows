using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.UI.Text;

namespace Rise.Lyrics;

// Renders the synced lyrics panel. Built in code so the extension does not need XAML compilation.
// State arrives as JSON from the player and seeks are sent back through the seek callback.
internal sealed class LyricsView
{
    private const double HeaderHeight = 40;

    private readonly Grid root = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Action<long> seek;
    private readonly Func<long> position;
    private readonly Action closePanel;

    private IReadOnlyList<LyricLineDto> displayLines = Array.Empty<LyricLineDto>();
    private bool isLoading;
    private bool hasMedia;
    private string source = "";
    private string sourceName = "";
    private string sourceUrl = "";
    private string videoId = "";
    private string submitter = "";
    private string submitterKeyId = "";
    private int activeIndex = -1;

    private readonly TranslateTransform headerTransform = new() { Y = -HeaderHeight };
    private readonly Grid header = new()
    {
        Height = HeaderHeight,
        Margin = new Thickness(4, 0, 4, 0),
        VerticalAlignment = VerticalAlignment.Top,
        Opacity = 0,
        Visibility = Visibility.Collapsed,
    };
    private readonly TranslateTransform contentTransform = new() { Y = 0 };
    private readonly Grid content = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private Storyboard? headerStoryboard;

    private readonly TextBlock headerTitle = new()
    {
        Text = ResourceStrings.Get("Lyrics_Title"),
        FontSize = 18,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly FontIcon emptyIcon = new() { Glyph = "\uF12E", FontSize = 36 };
    private readonly TextBlock emptyText = new()
    {
        Text = ResourceStrings.Get("Lyrics_No_Lyrics_Found"),
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
    };
    private readonly TextBlock loadingText = new()
    {
        Text = ResourceStrings.Get("Lyrics_Searching"),
        TextAlignment = TextAlignment.Center,
    };
    private Brush? rowHoverBrush;
    private Brush? rowPressedBrush;

    private readonly TextBlock offsetBadge = new()
    {
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(8, 0, 0, 0),
    };
    private readonly FontIcon resyncIcon = new() { Glyph = "\uE70E", FontSize = 15 };
    private readonly Button resyncButton = new()
    {
        Width = 32,
        Height = 32,
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel stack = new() { Spacing = LyricsSettings.DefaultLineSpacing, Padding = new Thickness(0, 4, 0, 16) };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly StackPanel emptyState = new()
    {
        Spacing = 10,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(16),
    };
    private readonly StackPanel loadingState = new()
    {
        Spacing = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly ProgressRing loadingRing = new() { IsActive = true, Width = 32, Height = 32 };
    private readonly TextBlock attribution = new()
    {
        Margin = new Thickness(4, 8, 4, 12),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private readonly DispatcherQueueTimer highlightTimer;
    private readonly DispatcherQueueTimer scrollIdleTimer;
    private readonly List<LyricVisual> visuals = new();
    // Rows further than this from the active line are not animated.
    private const int AnimatedWindow = 6;
    private int lastAnimatedIndex = -2;
    private readonly Dictionary<Border, (double Opacity, double Scale, bool Current)> appliedRowState = new(ReferenceEqualityComparer.Instance);
    private Storyboard? activeStoryboard;
    private bool userScrolling;
    private bool open;
    private bool isPointerOver;

    private FontFamily? lyricFont;
    private double lyricFontSize = LyricsSettings.DefaultFontSize;
    private FontWeight lyricFontWeight = FontWeights.Bold;
    private HorizontalAlignment lyricAlignment = HorizontalAlignment.Left;
    private bool wordSyncEnabled = true;
    private bool fadeInactiveEnabled = true;
    private int syncOffsetMs;

    private sealed class WordVisual
    {
        public required LyricWordDto Word { get; init; }
        public required TextBlock Block { get; init; }
        public required CompositeTransform Transform { get; init; }
        public bool IsLit { get; set; }
    }

    private sealed record LyricVisual(LyricLineDto Line, Border RowHost, FrameworkElement Container, ScaleTransform Scale, List<WordVisual> Words);

    // The host receives a standard Grid rather than a custom subclass, so WinUI can resolve its XAML metadata.
    internal Grid Root => root;

    internal LyricsView(
        Action<long> seek,
        Func<long> position,
        Action onTick,
        LyricsSettings initialSettings,
        Action closePanel)
    {
        this.seek = seek;
        this.position = position;
        this.closePanel = closePanel;

        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Padding = new Thickness(16, 12, 16, 0);
        root.SizeChanged += (_, e) => root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

        root.PointerEntered += (_, _) => SetHeaderHover(true);
        root.PointerExited += (_, _) => SetHeaderHover(false);
        root.PointerMoved += (_, _) => SetHeaderHover(true);
        root.PointerPressed += (_, _) => SetHeaderHover(true);

        BuildContentArea();
        BuildHeader();
        BuildAttributionFooter();

        scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnTouch), true);
        scroll.ViewChanged += (_, _) => { if (userScrolling) UpdateResyncChevron(); };

        highlightTimer = root.DispatcherQueue.CreateTimer();
        highlightTimer.Interval = TimeSpan.FromMilliseconds(25);
        highlightTimer.Tick += (_, _) =>
        {
            onTick();
            UpdateWordHighlights();
        };

        scrollIdleTimer = root.DispatcherQueue.CreateTimer();
        scrollIdleTimer.Interval = TimeSpan.FromMilliseconds(1800);
        scrollIdleTimer.IsRepeating = false;
        scrollIdleTimer.Tick += (_, _) => SetUserScrolling(false);

        root.Loaded += (_, _) =>
        {
            RefreshThemeBrushes();
            if (!open) return;
            highlightTimer.Start();
            lastAnimatedIndex = -2;
            AnimateActive(activeIndex);
            UpdateWordHighlights();
        };
        root.Unloaded += (_, _) => highlightTimer.Stop();
        root.ActualThemeChanged += (_, _) => RefreshThemeBrushes();
        ApplySettings(initialSettings);
    }

    private void BuildHeader()
    {
        header.RenderTransform = headerTransform;
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (ResourceBrush("TextFillColorPrimaryBrush") is { } primary)
            headerTitle.Foreground = primary;
        if (ResourceBrush("TextFillColorSecondaryBrush") is { } secondary)
            offsetBadge.Foreground = secondary;
        titlePanel.Children.Add(headerTitle);
        titlePanel.Children.Add(offsetBadge);
        header.Children.Add(titlePanel);

        var buttonStyle = Application.Current.Resources.TryGetValue("PlayerControlButtonStyle", out var styleObj)
            ? styleObj as Style
            : null;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        resyncButton.Content = resyncIcon;
        if (buttonStyle != null) resyncButton.Style = buttonStyle;
        ToolTipService.SetToolTip(resyncButton, ResourceStrings.Get("Lyrics_Resync"));
        resyncButton.Click += (_, _) =>
        {
            scrollIdleTimer.Stop();
            SetUserScrolling(false);
        };

        var closeButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE8BB", FontSize = 15 },
            Width = 32,
            Height = 32,
        };
        if (buttonStyle != null) closeButton.Style = buttonStyle;
        ToolTipService.SetToolTip(closeButton, ResourceStrings.Get("Lyrics_Close"));
        closeButton.Click += (_, _) => closePanel();

        actions.Children.Add(resyncButton);
        actions.Children.Add(closeButton);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);

        Canvas.SetZIndex(header, 1);
        Grid.SetRow(header, 0);
        root.Children.Add(header);
    }

    private void SetHeaderHover(bool hovered)
    {
        if (isPointerOver == hovered) return;
        isPointerOver = hovered;

        var fromHeaderY = headerTransform.Y;
        var fromHeaderOpacity = header.Opacity;
        var fromContentY = contentTransform.Y;

        headerStoryboard?.Stop();

        var toHeaderY = hovered ? 0.0 : -HeaderHeight;
        var toHeaderOpacity = hovered ? 1.0 : 0.0;
        var toContentY = hovered ? HeaderHeight : 0.0;

        if (hovered) header.Visibility = Visibility.Visible;

        headerTransform.Y = toHeaderY;
        header.Opacity = toHeaderOpacity;
        contentTransform.Y = toContentY;

        var duration = new Duration(TimeSpan.FromMilliseconds(220));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var sb = new Storyboard();
        AddTransition(sb, headerTransform, nameof(TranslateTransform.Y), fromHeaderY, toHeaderY, duration, ease);
        AddTransition(sb, header, nameof(UIElement.Opacity), fromHeaderOpacity, toHeaderOpacity, duration, ease);
        AddTransition(sb, contentTransform, nameof(TranslateTransform.Y), fromContentY, toContentY, duration, ease);
        sb.Completed += (_, _) =>
        {
            if (headerStoryboard != sb) return;
            headerStoryboard = null;
            if (!isPointerOver) header.Visibility = Visibility.Collapsed;
        };
        headerStoryboard = sb;
        sb.Begin();
    }

    private void BuildContentArea()
    {
        var secondary = ResourceBrush("TextFillColorSecondaryBrush");
        if (secondary != null)
        {
            emptyIcon.Foreground = secondary;
            emptyText.Foreground = secondary;
            loadingText.Foreground = secondary;
        }
        emptyState.Children.Add(emptyIcon);
        emptyState.Children.Add(emptyText);

        loadingState.Children.Add(loadingRing);
        loadingState.Children.Add(loadingText);

        content.RenderTransform = contentTransform;
        content.Children.Add(emptyState);
        content.Children.Add(loadingState);
        content.Children.Add(scroll);
        scroll.Content = stack;
        Grid.SetRow(content, 0);
        root.Children.Add(content);
    }

    private void BuildAttributionFooter()
    {
        if (ResourceBrush("TextFillColorSecondaryBrush") is { } secondary)
            attribution.Foreground = secondary;
        Grid.SetRow(attribution, 1);
        root.Children.Add(attribution);
    }

    // Applies a state snapshot from the player. Rebuilds are deferred until the panel is open.
    internal void ApplyState(LyricsStateDto state)
    {
        var incoming = state.DisplayLines ?? Array.Empty<LyricLineDto>();
        var linesChanged = !ReferenceEquals(displayLines, incoming);
        var loadingChanged = isLoading != state.IsLoading;
        displayLines = incoming;
        isLoading = state.IsLoading;
        hasMedia = state.HasMedia;
        source = state.Source ?? "";
        sourceName = state.SourceName ?? "";
        sourceUrl = state.SourceUrl ?? "";
        videoId = state.VideoId ?? "";
        submitter = state.Submitter ?? "";
        submitterKeyId = state.SubmitterKeyId ?? "";
        UpdateAttribution();
        if (open && (linesChanged || loadingChanged)) Rebuild();
    }

    internal void ApplySettings(LyricsSettings settings)
    {
        lyricFont = null;
        if (!string.IsNullOrWhiteSpace(settings.FontFamily))
        {
            try { lyricFont = new FontFamily(settings.FontFamily); }
            catch (Exception) { lyricFont = null; }
        }
        lyricFontSize = settings.FontSize;
        lyricFontWeight = SystemFonts.ParseFontWeight(settings.FontWeight);
        lyricAlignment = ParseAlignment(settings.TextAlignment);
        stack.Spacing = settings.LineSpacing;
        wordSyncEnabled = settings.WordSync;
        fadeInactiveEnabled = settings.FadeInactiveLines;
        syncOffsetMs = settings.SyncOffsetMs;

        offsetBadge.Visibility = syncOffsetMs == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (syncOffsetMs != 0)
            offsetBadge.Text = FormatOffset(syncOffsetMs);

        if (open) Rebuild();
    }

    // Called when the player reports a new active line, by index into the display lines.
    internal void ApplyActive(int index) => AnimateActive(index);

    // Opens or closes the panel. Highlighting runs only while it is open.
    internal void SetActive(bool active)
    {
        open = active;
        if (active)
        {
            Rebuild();
            highlightTimer.Start();
            UpdateWordHighlights();
        }
        else
        {
            highlightTimer.Stop();
        }
    }

    private void UpdateAttribution()
    {
        attribution.Visibility = string.IsNullOrEmpty(source) ? Visibility.Collapsed : Visibility.Visible;
        attribution.Inlines.Clear();
        if (string.IsNullOrEmpty(source)) return;

        if (videoId.Length > 0 && source == LyricsLoader.UnisonSource)
        {
            attribution.Inlines.Add(new Run { Text = ResourceStrings.Get("Lyrics_From_Prefix") });
            attribution.Inlines.Add(CreateLink("Unison", $"https://unison.betterlyrics.org/song/{videoId}"));
            if (submitter.Length > 0)
            {
                attribution.Inlines.Add(new Run { Text = ResourceStrings.Get("Lyrics_Submitted_By_Separator") });
                var curator = submitterKeyId.Length > 0
                    ? $"https://unison.betterlyrics.org/curator/{submitterKeyId}"
                    : $"https://unison.betterlyrics.org/song/{videoId}";
                attribution.Inlines.Add(CreateLink(submitter, curator));
            }
            return;
        }

        if (source == LyricsLoader.LrcmuxSource)
        {
            attribution.Inlines.Add(new Run { Text = ResourceStrings.Get("Lyrics_From_Prefix") });
            attribution.Inlines.Add(CreateLink("lrcmux", "https://lrcmux.dev"));
            if (sourceName.Length > 0)
            {
                attribution.Inlines.Add(new Run { Text = " · " });
                if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out _))
                    attribution.Inlines.Add(CreateLink(sourceName, sourceUrl));
                else
                    attribution.Inlines.Add(new Run { Text = sourceName });
            }
            return;
        }

        if (source == LyricsLoader.LrclibSource)
        {
            attribution.Inlines.Add(new Run { Text = ResourceStrings.Get("Lyrics_From_Prefix") });
            attribution.Inlines.Add(CreateLink("LRCLIB", "https://lrclib.net"));
            return;
        }

        attribution.Inlines.Add(new Run { Text = ResourceStrings.Format("Lyrics_Source_Label", source) });
    }

    private Hyperlink CreateLink(string text, string url)
    {
        var link = new Hyperlink();
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) link.NavigateUri = uri;
        link.Foreground = AccentBrush();
        link.Inlines.Add(new Run { Text = text });
        return link;
    }

    private void ApplyLyricFont(TextBlock block)
    {
        if (lyricFont != null) block.FontFamily = lyricFont;
    }

    private void Rebuild()
    {
        activeStoryboard?.Stop();
        activeStoryboard = null;
        stack.Children.Clear();
        visuals.Clear();
        appliedRowState.Clear();
        lastAnimatedIndex = -2;

        var hasLines = displayLines.Count > 0;
        loadingState.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        emptyState.Visibility = !hasLines && !isLoading ? Visibility.Visible : Visibility.Collapsed;
        scroll.Visibility = hasLines ? Visibility.Visible : Visibility.Collapsed;

        rowHoverBrush = ResourceBrush("SubtleFillColorSecondaryBrush");
        rowPressedBrush = ResourceBrush("SubtleFillColorTertiaryBrush");
        var textAlign = ToTextAlignment(lyricAlignment);
        var originX = lyricAlignment switch
        {
            HorizontalAlignment.Center => 0.5,
            HorizontalAlignment.Right => 1.0,
            _ => 0.0,
        };

        foreach (var line in displayLines)
        {
            if (line is null) continue;
            var scale = new ScaleTransform { ScaleX = 0.88, ScaleY = 0.88 };
            var isCredits = !line.HasTimestamp;
            FrameworkElement container;
            var words = new List<WordVisual>();

            if (wordSyncEnabled && line.HasWordTiming)
            {
                var wrap = new WordWrapPanel
                {
                    Alignment = lyricAlignment,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    RenderTransformOrigin = new Point(originX, 0.5),
                    RenderTransform = scale,
                };
                foreach (var word in line.Words ?? Array.Empty<LyricWordDto>())
                {
                    if (word is null) continue;
                    var wordText = word.Text ?? "";
                    var hasTrailingSpace = wordText.Length > 0 && char.IsWhiteSpace(wordText[^1]);
                    var display = wordText.TrimEnd();
                    if (display.Length == 0) continue;
                    var transform = new CompositeTransform { ScaleX = 0.95, ScaleY = 0.95, TranslateY = 0 };
                    var tb = new TextBlock
                    {
                        Text = display,
                        FontSize = lyricFontSize,
                        FontWeight = lyricFontWeight,
                        Opacity = 0.38,
                        Margin = hasTrailingSpace ? new Thickness(0, 0, 7, 0) : new Thickness(0),
                        RenderTransformOrigin = new Point(0.5, 0.7),
                        RenderTransform = transform,
                    };
                    ApplyLyricFont(tb);
                    wrap.Children.Add(tb);
                    words.Add(new WordVisual { Word = word, Block = tb, Transform = transform });
                }
                container = wrap;
            }
            else
            {
                var plain = new TextBlock
                {
                    Text = line.Text ?? "",
                    FontSize = isCredits ? Math.Max(13, lyricFontSize * 0.65) : lyricFontSize,
                    FontWeight = isCredits ? FontWeights.SemiBold : lyricFontWeight,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = textAlign,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Opacity = isCredits ? 0.7 : 1,
                    RenderTransformOrigin = new Point(originX, 0.5),
                    RenderTransform = scale,
                };
                ApplyLyricFont(plain);
                container = plain;
            }

            var normalBg = new SolidColorBrush(Colors.Transparent);
            var rowHost = new Border
            {
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = normalBg,
                Child = container,
                ContextFlyout = CreateLineContextFlyout(line),
            };
            rowHost.PointerEntered += (_, _) => { if (rowHoverBrush is not null) rowHost.Background = rowHoverBrush; };
            rowHost.PointerReleased += (_, _) => { if (rowHoverBrush is not null) rowHost.Background = rowHoverBrush; };
            rowHost.PointerExited += (_, _) => rowHost.Background = normalBg;
            rowHost.PointerPressed += (_, _) => { if (rowPressedBrush is not null) rowHost.Background = rowPressedBrush; };
            if (line.HasTimestamp)
                rowHost.Tapped += (_, _) => seek(line.TimeMs);

            stack.Children.Add(rowHost);
            visuals.Add(new LyricVisual(line, rowHost, container, scale, words));
        }

        AnimateActive(activeIndex);
        RefreshThemeBrushes();
    }

    private MenuFlyout CreateLineContextFlyout(LyricLineDto line)
    {
        var flyout = new MenuFlyout();

        var jumpItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Lyrics_Context_Jump"),
            Icon = new FontIcon { Glyph = "\uE768" },
            IsEnabled = line.HasTimestamp,
        };
        jumpItem.Click += (_, _) => seek(line.TimeMs);
        flyout.Items.Add(jumpItem);

        var copyItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Lyrics_Context_Copy"),
            Icon = new FontIcon { Glyph = "\uE8C8" },
            IsEnabled = !string.IsNullOrWhiteSpace(line.Text),
        };
        copyItem.Click += (_, _) => CopyLineText(line.Text ?? "");
        flyout.Items.Add(copyItem);

        return flyout;
    }

    private static void CopyLineText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    // Only real user input marks scrolling; programmatic ChangeView calls for the active line must not.
    private void OnWheel(object sender, PointerRoutedEventArgs e) => MarkUserScrolling();

    private void OnTouch(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) MarkUserScrolling();
    }

    private void MarkUserScrolling()
    {
        SetUserScrolling(true);
        scrollIdleTimer.Stop();
        scrollIdleTimer.Start();
    }

    private void SetUserScrolling(bool scrolling)
    {
        if (userScrolling == scrolling) return;
        userScrolling = scrolling;
        resyncButton.Visibility = scrolling && activeIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (scrolling) UpdateResyncChevron();
        lastAnimatedIndex = -2;
        AnimateActive(activeIndex);
        RefreshThemeBrushes();
    }

    private void UpdateResyncChevron()
    {
        if (activeIndex < 0 || activeIndex >= visuals.Count) return;
        try
        {
            var pt = visuals[activeIndex].RowHost.TransformToVisual(stack).TransformPoint(new Point(0, 0));
            resyncIcon.Glyph = pt.Y < scroll.VerticalOffset ? "\uE70E" : "\uE70D";
        }
        catch { }
    }

    private Brush? ResourceBrush(string key)
    {
        try
        {
            var isDark = root.ActualTheme == ElementTheme.Dark
                || (root.ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            if (FindThemeBrush(Application.Current.Resources, isDark, key) is { } themed)
                return themed;

            return key switch
            {
                "TextFillColorPrimaryBrush" => new SolidColorBrush(isDark ? Colors.White : Windows.UI.Color.FromArgb(0xE4, 0, 0, 0)),
                "TextFillColorSecondaryBrush" => new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(0xC5, 255, 255, 255) : Windows.UI.Color.FromArgb(0x9E, 0, 0, 0)),
                "AccentTextFillColorPrimaryBrush" => new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 0x60, 0xCD, 0xFF) : Windows.UI.Color.FromArgb(255, 0x00, 0x5F, 0xB8)),
                _ => Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null,
            };
        }
        catch (Exception) { return null; }
    }

    private static Brush? FindThemeBrush(ResourceDictionary dict, bool isDark, string key)
    {
        var primaryKey = isDark ? "Dark" : "Light";
        if (TryGetThemeDictionaryBrush(dict, primaryKey, key) is { } primary)
            return primary;
        if (isDark && TryGetThemeDictionaryBrush(dict, "Default", key) is { } def)
            return def;

        for (var i = dict.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (FindThemeBrush(dict.MergedDictionaries[i], isDark, key) is { } mergedBrush)
                return mergedBrush;
        }

        return null;
    }

    private static Brush? TryGetThemeDictionaryBrush(ResourceDictionary dict, string themeKey, string key) =>
        dict.ThemeDictionaries.TryGetValue(themeKey, out var themeObj) &&
        themeObj is ResourceDictionary themeDict &&
        themeDict.TryGetValue(key, out var value)
            ? value as Brush
            : null;

    private Brush AccentBrush() => ResourceBrush("AccentTextFillColorPrimaryBrush")
        ?? new SolidColorBrush(Colors.DodgerBlue);

    private void RefreshThemeBrushes()
    {
        var primary = ResourceBrush("TextFillColorPrimaryBrush");
        var secondary = ResourceBrush("TextFillColorSecondaryBrush");
        var accent = AccentBrush();
        rowHoverBrush = ResourceBrush("SubtleFillColorSecondaryBrush");
        rowPressedBrush = ResourceBrush("SubtleFillColorTertiaryBrush");

        if (primary is not null) headerTitle.Foreground = primary;
        if (secondary is not null)
        {
            offsetBadge.Foreground = secondary;
            emptyIcon.Foreground = secondary;
            emptyText.Foreground = secondary;
            loadingText.Foreground = secondary;
            attribution.Foreground = secondary;
        }
        foreach (var inline in attribution.Inlines)
        {
            if (inline is Hyperlink link) link.Foreground = accent;
        }

        for (var index = 0; index < visuals.Count; index++)
        {
            var (_, _, container, _, words) = visuals[index];
            var textBrush = index == activeIndex ? accent : primary;
            if (textBrush is null) continue;
            if (container is TextBlock single) single.Foreground = textBrush;
            foreach (var w in words) w.Block.Foreground = textBrush;
        }
    }

    private void AnimateActive(int active)
    {
        activeIndex = active;
        resyncButton.Visibility = userScrolling && active >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (userScrolling) UpdateResyncChevron();
        if (lastAnimatedIndex == active) return;
        lastAnimatedIndex = active;
        if (visuals.Count == 0) return;

        activeStoryboard?.Stop();
        activeStoryboard = null;

        var canAnimate = open && root.IsLoaded;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(260));
        var storyboard = new Storyboard();

        Border? activeHost = null;
        for (var index = 0; index < visuals.Count; index++)
        {
            var (_, rowHost, container, scale, words) = visuals[index];
            var isCurrent = index == activeIndex;
            if (isCurrent) activeHost = rowHost;

            rowHost.Margin = isCurrent ? new Thickness(0, 8, 0, 8) : new Thickness(0);

            var distance = activeIndex < 0 ? 0 : Math.Abs(index - activeIndex);
            double targetOpacity;
            if (isCurrent || userScrolling)
                targetOpacity = 1.0;
            else if (fadeInactiveEnabled)
                targetOpacity = Math.Max(0.12, 0.82 - 0.12 * (distance - 1));
            else
                targetOpacity = 0.72;

            var targetScale = isCurrent ? 1.0 : 0.88;
            var state = (targetOpacity, targetScale, isCurrent);
            if (appliedRowState.TryGetValue(rowHost, out var previous) && previous == state) continue;
            appliedRowState[rowHost] = state;

            // Theme brushes can be missing in an extension context; never assign null to Foreground.
            var textBrush = isCurrent ? AccentBrush() : ResourceBrush("TextFillColorPrimaryBrush");
            if (textBrush is not null)
            {
                if (container is TextBlock single) single.Foreground = textBrush;
                foreach (var w in words) w.Block.Foreground = textBrush;
            }

            var fromOpacity = container.Opacity;
            var fromScaleX = scale.ScaleX;
            var fromScaleY = scale.ScaleY;

            // Set the resting values before starting FillBehavior.Stop animations so opacity is never stuck dimmed.
            container.Opacity = targetOpacity;
            scale.ScaleX = targetScale;
            scale.ScaleY = targetScale;

            if (!canAnimate || distance > AnimatedWindow) continue;

            AddTransition(storyboard, container, nameof(UIElement.Opacity), fromOpacity, targetOpacity, duration, ease);
            AddTransition(storyboard, scale, nameof(ScaleTransform.ScaleX), fromScaleX, targetScale, duration, ease);
            AddTransition(storyboard, scale, nameof(ScaleTransform.ScaleY), fromScaleY, targetScale, duration, ease);

            if (!isCurrent && words.Count > 0)
            {
                foreach (var w in words)
                {
                    if (!w.IsLit) continue;
                    w.IsLit = false;
                    AddWordAnimations(storyboard, w, lit: false);
                }
            }
        }

        if (storyboard.Children.Count > 0)
        {
            activeStoryboard = storyboard;
            storyboard.Completed += (_, _) =>
            {
                if (activeStoryboard == storyboard) activeStoryboard = null;
                if (activeIndex >= 0 && activeIndex < visuals.Count)
                    visuals[activeIndex].Container.Opacity = 1.0;
            };
            storyboard.Begin();
        }

        if (activeHost != null && open && !userScrolling)
        {
            // Scroll after the current layout pass; changing the offset mid-layout re-enters layout and can cycle.
            root.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    var pt = activeHost.TransformToVisual(stack).TransformPoint(new Point(0, 0));
                    var topOffset = Math.Max(0, pt.Y - 4);
                    if (Math.Abs(topOffset - scroll.VerticalOffset) < 1) return;
                    scroll.ChangeView(null, topOffset, null, disableAnimation: false);
                }
                catch { }
            });
        }
    }

    private static void AddTransition(Storyboard storyboard, DependencyObject target, string property, double from, double to, Duration duration, EasingFunctionBase ease)
    {
        if (Math.Abs(from - to) < 0.001) return;
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EnableDependentAnimation = true,
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        storyboard.Children.Add(anim);
    }

    private void UpdateWordHighlights()
    {
        if (!hasMedia || !wordSyncEnabled) return;
        if (activeIndex < 0 || activeIndex >= visuals.Count) return;
        var visual = visuals[activeIndex];
        if (!visual.Line.HasWordTiming) return;

        var pos = position();
        var storyboard = new Storyboard();
        foreach (var w in visual.Words)
        {
            var shouldLight = w.Word.TimeMs <= pos + 40;
            if (shouldLight == w.IsLit) continue;
            w.IsLit = shouldLight;
            AddWordAnimations(storyboard, w, shouldLight);
        }
        if (storyboard.Children.Count > 0) storyboard.Begin();
    }

    private static void AddWordAnimations(Storyboard storyboard, WordVisual word, bool lit)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(140));
        var fromOpacity = word.Block.Opacity;
        var fromScaleX = word.Transform.ScaleX;
        var fromScaleY = word.Transform.ScaleY;
        var fromY = word.Transform.TranslateY;

        var toOpacity = lit ? 1.0 : 0.38;
        var toScale = lit ? 1.04 : 0.95;
        var toY = lit ? -2.0 : 0.0;

        word.Block.Opacity = toOpacity;
        word.Transform.ScaleX = toScale;
        word.Transform.ScaleY = toScale;
        word.Transform.TranslateY = toY;

        AddTransition(storyboard, word.Block, nameof(UIElement.Opacity), fromOpacity, toOpacity, duration, ease);
        AddTransition(storyboard, word.Transform, nameof(CompositeTransform.ScaleX), fromScaleX, toScale, duration, ease);
        AddTransition(storyboard, word.Transform, nameof(CompositeTransform.ScaleY), fromScaleY, toScale, duration, ease);
        AddTransition(storyboard, word.Transform, nameof(CompositeTransform.TranslateY), fromY, toY, duration, ease);
    }

    private static string FormatOffset(int ms) =>
        ms > 0 ? $"+{ms} ms" : $"{ms} ms";

    private static HorizontalAlignment ParseAlignment(string value) => value switch
    {
        "Center" => HorizontalAlignment.Center,
        "Right" => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Left,
    };

    private static TextAlignment ToTextAlignment(HorizontalAlignment alignment) => alignment switch
    {
        HorizontalAlignment.Center => TextAlignment.Center,
        HorizontalAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left,
    };

    private sealed class WordWrapPanel : Panel
    {
        internal HorizontalAlignment Alignment { get; set; } = HorizontalAlignment.Left;

        protected override Size MeasureOverride(Size availableSize)
        {
            double x = 0, y = 0, rowHeight = 0, maxWidth = 0;
            var limit = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
            foreach (var child in Children)
            {
                child.Measure(new Size(limit, availableSize.Height));
                var sz = child.DesiredSize;
                if (x > 0 && x + sz.Width > limit)
                {
                    maxWidth = Math.Max(maxWidth, x);
                    x = 0;
                    y += rowHeight + 4;
                    rowHeight = 0;
                }
                x += sz.Width;
                rowHeight = Math.Max(rowHeight, sz.Height);
            }
            maxWidth = Math.Max(maxWidth, x);
            // Never report more width than the parent offered, otherwise the parent re-measures and the layout can cycle.
            var width = double.IsInfinity(availableSize.Width) ? maxWidth : Math.Min(maxWidth, availableSize.Width);
            return new Size(width, y + rowHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var rows = new List<(List<UIElement> Items, double Width, double Height)>();
            var current = new List<UIElement>();
            double rowWidth = 0, rowHeight = 0;

            foreach (var child in Children)
            {
                var sz = child.DesiredSize;
                if (current.Count > 0 && rowWidth + sz.Width > finalSize.Width)
                {
                    rows.Add((current, rowWidth, rowHeight));
                    current = new List<UIElement>();
                    rowWidth = 0;
                    rowHeight = 0;
                }
                current.Add(child);
                rowWidth += sz.Width;
                rowHeight = Math.Max(rowHeight, sz.Height);
            }
            if (current.Count > 0) rows.Add((current, rowWidth, rowHeight));

            double y = 0;
            foreach (var (items, width, height) in rows)
            {
                double x = Alignment switch
                {
                    HorizontalAlignment.Center => Math.Max(0, (finalSize.Width - width) / 2),
                    HorizontalAlignment.Right => Math.Max(0, finalSize.Width - width),
                    _ => 0,
                };
                foreach (var item in items)
                {
                    var sz = item.DesiredSize;
                    item.Arrange(new Rect(x, y, sz.Width, sz.Height));
                    x += sz.Width;
                }
                y += height + 4;
            }
            return finalSize;
        }
    }
}
