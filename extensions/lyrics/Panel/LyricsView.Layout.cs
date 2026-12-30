using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Rise.Lyrics;

// Everything around the lines: the buttons over them, the Customise menu, the loading and empty states and the credits.
internal sealed partial class LyricsView
{
    private const double FontSizeStep = 2;
    private const int OffsetStepMs = 100;
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(180);
    // How much of the width each waiting line takes, so they look like a verse.
    private static readonly double[] LoadingLines = [0.72, 0.9, 0.55, 0.82, 0.64, 0.4];

    private readonly StackPanel stack = new();
    private readonly StackPanel credits = new() { Spacing = 8 };
    private readonly ScrollView scroll = new()
    {
        VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollingScrollMode.Disabled,
    };
    private readonly StackPanel loading = new() { Spacing = 18, Margin = new Thickness(10, 0, 10, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel empty = new()
    {
        Spacing = 10,
        Margin = new Thickness(16),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private readonly FontIcon emptyIcon = new() { Glyph = "\uF12E", FontSize = 36 };
    private readonly TextBlock emptyText = new()
    {
        Text = ResourceStrings.Get("Lyrics_No_Lyrics_Found"),
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
    };
    private readonly Border tools = new()
    {
        Padding = new Thickness(4),
        Margin = new Thickness(0, 0, 4, 0),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Opacity = 0,
        IsHitTestVisible = false,
        OpacityTransition = new ScalarTransition { Duration = FadeTime },
    };
    private readonly Button customise = new() { Content = new FontIcon { Glyph = "\uE8D2", FontSize = 15 } };
    // Hidden until the player says whether the sidebar is pinned. An older player never does, as it cannot pin it.
    private readonly ToggleButton pin = new() { Content = new FontIcon { Glyph = "\uE718", FontSize = 15 }, Visibility = Visibility.Collapsed };
    private readonly FontIcon jumpIcon = new() { Glyph = "\uE70E", FontSize = 12 };
    private readonly Button jump = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 20),
        Padding = new Thickness(14, 7, 16, 7),
        CornerRadius = new CornerRadius(16),
        Opacity = 0,
        IsHitTestVisible = false,
        IsTabStop = false,
        OpacityTransition = new ScalarTransition { Duration = FadeTime },
        Translation = new Vector3(0, 12, 0),
        TranslationTransition = new Vector3Transition { Duration = FadeTime },
    };
    private Storyboard? loadingPulse;
    private bool isPointerOver;
    private bool isCustomising;

    private void BuildLayout()
    {
        Root.Padding = new Thickness(16, 12, 16, 0);
        Root.SizeChanged += (_, e) => Root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

        scroll.Content = stack;
        stack.RightTapped += OnRowsRightTapped;
        BuildEmptyState();
        BuildTools();
        BuildJumpButton();
        foreach (var layer in new UIElement[] { loading, empty, scroll, jump, tools }) Root.Children.Add(layer);

        Root.PointerEntered += (_, _) => SetPointerOver(true);
        Root.PointerMoved += (_, _) => SetPointerOver(true);
        Root.PointerExited += (_, e) =>
        {
            // A finger always leaves when it lifts, which would take the buttons away before they could be tapped.
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) SetPointerOver(false);
        };
        tools.GotFocus += (_, _) => ShowTools();
        tools.LostFocus += (_, _) => ShowTools();
    }

    private void BuildEmptyState()
    {
        var searchAgain = new Button { Content = ResourceStrings.Get("Lyrics_Search_Again"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        searchAgain.Click += (_, _) => host.SearchAgain();
        empty.Children.Add(emptyIcon);
        empty.Children.Add(emptyText);
        empty.Children.Add(searchAgain);
    }

    private void BuildTools()
    {
        var close = new Button { Content = new FontIcon { Glyph = "\uE8BB", FontSize = 13 } };
        close.Click += (_, _) => host.Close();
        customise.Click += (_, _) => OpenCustomise();
        pin.Click += (_, _) => host.TogglePin();
        Name(customise, "Lyrics_Customise");
        Name(pin, "Lyrics_Pin");
        Name(close, "Lyrics_Close");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var button in new ButtonBase[] { customise, pin, close })
        {
            button.Width = 32;
            button.Height = 32;
            button.Padding = new Thickness(0);
            if (Application.Current.Resources.TryGetValue(button is ToggleButton ? "PlayerControlToggleButtonStyle" : "PlayerControlButtonStyle", out var found) && found is Style playerStyle) button.Style = playerStyle;
            buttons.Children.Add(button);
        }
        tools.Child = buttons;
    }

    private void BuildJumpButton()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(jumpIcon);
        content.Children.Add(new TextBlock { Text = ResourceStrings.Get("Lyrics_Resync") });
        jump.Content = content;
        jump.Click += (_, _) => SetBrowsing(false);
    }

    internal void ShowPinned(bool? isPinned)
    {
        pin.IsChecked = isPinned == true;
        pin.Visibility = VisibleWhen(isPinned is not null);
    }

    private static void Name(ButtonBase button, string key)
    {
        var name = ResourceStrings.Get(key);
        ToolTipService.SetToolTip(button, name);
        AutomationProperties.SetName(button, name);
    }

    private void ApplyColours(LyricStyle look)
    {
        // The rows' own colours, so only the background of a button is left to its style.
        var clear = new SolidColorBrush(Colors.Transparent);
        foreach (var key in new[] { "ButtonBackground", "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) stack.Resources[key] = clear;
        stack.Resources["ButtonBackgroundPointerOver"] = Brush("SubtleFillColorSecondaryBrush") ?? clear;
        stack.Resources["ButtonBackgroundPressed"] = Brush("SubtleFillColorTertiaryBrush") ?? clear;

        var secondary = Brush("TextFillColorSecondaryBrush") ?? look.Text;
        emptyIcon.Foreground = secondary;
        emptyText.Foreground = secondary;
        tools.Background = Brush("AcrylicInAppFillColorDefaultBrush");
        tools.BorderBrush = Brush("SurfaceStrokeColorFlyoutBrush");
        jump.Background = Brush("AcrylicInAppFillColorDefaultBrush") ?? jump.Background;
    }

    private void ShowState()
    {
        var hasLines = state.Rows.Count > 0;
        scroll.Visibility = VisibleWhen(hasLines);
        empty.Visibility = VisibleWhen(!hasLines && !state.IsLoading);
        loading.Visibility = VisibleWhen(!hasLines && state.IsLoading);

        loadingPulse?.Stop();
        loadingPulse = null;
        loading.Children.Clear();
        if (hasLines || !state.IsLoading) return;
        BuildLoadingLines();
    }

    // Faint bars where the lines will be, brightening one after another.
    private void BuildLoadingLines()
    {
        loading.Padding = new Thickness(0, TopRoom, 0, 0);
        AutomationProperties.SetName(loading, ResourceStrings.Get("Lyrics_Searching"));
        var width = Math.Max(160, Root.ActualWidth - 60);
        var story = new Storyboard();
        for (var i = 0; i < LoadingLines.Length; i++)
        {
            var line = new Border
            {
                Width = width * LoadingLines[i],
                Height = host.Settings.FontSize * 0.9,
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = style?.Alignment ?? HorizontalAlignment.Left,
                Background = style?.Text,
                Opacity = 0.1,
            };
            loading.Children.Add(line);
            var brighten = new DoubleAnimation
            {
                From = 0.07,
                To = 0.22,
                Duration = TimeSpan.FromMilliseconds(750),
                BeginTime = TimeSpan.FromMilliseconds(110 * i),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(brighten, line);
            Storyboard.SetTargetProperty(brighten, nameof(UIElement.Opacity));
            story.Children.Add(brighten);
        }
        if (!CanAnimate) return;
        loadingPulse = story;
        story.Begin();
    }

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void SetPointerOver(bool isOver)
    {
        if (isPointerOver == isOver) return;
        isPointerOver = isOver;
        ShowTools();
    }

    // The buttons lie over the lines and never move them.
    private void ShowTools()
    {
        var isShown = isPointerOver || isCustomising || customise.FocusState == FocusState.Keyboard ||
            (tools.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is ButtonBase { FocusState: FocusState.Keyboard } focused && IsTool(focused));
        tools.Opacity = isShown ? 1 : 0;
        tools.IsHitTestVisible = isShown;
    }

    private bool IsTool(ButtonBase button) => tools.Child is StackPanel buttons && buttons.Children.Contains(button);

    private void ShowJumpButton(bool isShown)
    {
        jump.Opacity = isShown ? 1 : 0;
        jump.IsHitTestVisible = isShown;
        jump.IsTabStop = isShown;
        jump.Translation = new Vector3(0, isShown ? 0 : 12, 0);
        PointJumpButton();
    }

    // The arrow points to where the current line is from here.
    private void PointJumpButton()
    {
        if (!isBrowsing || current < 0 || current >= rows.Count) return;
        jumpIcon.Glyph = rows[current].Element.ActualOffset.Y < scroll.VerticalOffset ? "\uE70E" : "\uE70D";
    }

    // One menu made when it is asked for, in place of one for every line.
    private void OnRowsRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var row = FindRow(e.OriginalSource as DependencyObject);
        var menu = new MenuFlyout();
        if (row is { IsTimed: true }) menu.Items.Add(MenuItem("Lyrics_Context_Jump", "\uE768", () => PlayFrom(row)));
        if (row is { Text.Length: > 0 }) menu.Items.Add(MenuItem("Lyrics_Context_Copy", "\uE8C8", () => Copy(row.Text)));
        if (state.Rows.Count > 0) menu.Items.Add(MenuItem("Lyrics_Context_Copy_All", "\uF0E3", () => Copy(AllText())));
        if (menu.Items.Count == 0) return;
        e.Handled = true;
        menu.ShowAt(stack, e.GetPosition(stack));
    }

    private LyricRow? FindRow(DependencyObject? element)
    {
        for (; element is not null && element != stack; element = VisualTreeHelper.GetParent(element))
        {
            foreach (var row in rows)
                if (row.Element == element) return row.Row;
        }
        return null;
    }

    private static MenuFlyoutItem MenuItem(string key, string glyph, Action onClick)
    {
        var item = new MenuFlyoutItem { Text = ResourceStrings.Get(key), Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => onClick();
        return item;
    }

    // Each part has a heading and a card of rows. What is left out here is in the player's settings, one click away.
    private void OpenCustomise()
    {
        // Read again after each change.
        LyricsSettings Settings() => host.Settings;
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 308 };
        panel.Children.Add(new TextBlock
        {
            Text = ResourceStrings.Get("Lyrics_Customise"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        });
        panel.Children.Add(Group("Lyrics_Customise_Text",
            Stepper("\uE8E9", "Lyrics_Customise_Size", null, () => Settings().FontSize.ToString("0", CultureInfo.CurrentCulture),
                steps => host.ChangeSetting("fontSize", Settings().FontSize + (steps * FontSizeStep))),
            Stepper("\uE8FD", "Lyrics_Customise_Spacing", null, () => Settings().LineSpacing.ToString("0", CultureInfo.CurrentCulture),
                steps => host.ChangeSetting("lineSpacing", Settings().LineSpacing + (steps * FontSizeStep)))));
        panel.Children.Add(Group("Lyrics_Customise_Timing",
            Stepper("\uE916", "Lyrics_Customise_SyncOffset", "Lyrics_Customise_SyncOffset_Hint", () => FormatOffset(Settings().SyncOffsetMs),
                steps => host.ChangeSetting("syncOffsetMs", Settings().SyncOffsetMs + (steps * OffsetStepMs)))));
        panel.Children.Add(Group("Lyrics_Customise_Highlight",
            Toggle("\uE7E6", "Lyrics_Customise_WordSync", Settings().WordSync, isOn => host.ChangeSetting("wordSync", isOn)),
            Toggle("\uE793", "Lyrics_Customise_FadeInactive", Settings().FadeInactiveLines, isOn => host.ChangeSetting("fadeInactiveLines", isOn))));

        var moreContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        moreContent.Children.Add(new FontIcon { Glyph = "\uE713", FontSize = 14 });
        moreContent.Children.Add(new TextBlock { Text = ResourceStrings.Get("Lyrics_Customise_MoreSettings") });
        var more = new HyperlinkButton { Content = moreContent, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 6, 8, 6) };
        AutomationProperties.SetName(more, ResourceStrings.Get("Lyrics_Customise_MoreSettings"));
        more.Click += (_, _) =>
        {
            flyout.Hide();
            host.ShowSettings();
        };
        panel.Children.Add(more);

        flyout.Content = panel;
        flyout.Closed += (_, _) =>
        {
            isCustomising = false;
            ShowTools();
        };
        isCustomising = true;
        flyout.ShowAt(customise);
    }

    private static string FormatOffset(int ms) => string.Create(CultureInfo.CurrentCulture, $"{ms:+0;-0;0} ms");

    private StackPanel Group(string headingKey, params Grid[] rows)
    {
        var card = new StackPanel();
        foreach (var row in rows)
        {
            if (card.Children.Count > 0) card.Children.Add(new Border { Height = 1, Background = Brush("DividerStrokeColorDefaultBrush") });
            card.Children.Add(row);
        }
        var heading = new TextBlock
        {
            Text = ResourceStrings.Get(headingKey),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorSecondaryBrush"),
        };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        var group = new StackPanel { Spacing = 4 };
        group.Children.Add(heading);
        group.Children.Add(new Border
        {
            Child = card,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
        });
        return group;
    }

    // An icon, what the setting is called, and the control that changes it.
    private Grid Row(string glyph, string label, string? hint, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 6, 8, 6), MinHeight = 44 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        var name = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 2);
        row.Children.Add(control);
        if (hint is null)
        {
            // The one line sits in the middle of the row.
            row.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            return row;
        }
        var explanation = new TextBlock
        {
            Text = hint,
            FontSize = 12,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 4, 4),
        };
        Grid.SetRow(explanation, 1);
        Grid.SetColumn(explanation, 1);
        Grid.SetColumnSpan(explanation, 2);
        row.Children.Add(explanation);
        return row;
    }

    private Grid Stepper(string glyph, string key, string? hintKey, Func<string> value, Action<int> step)
    {
        var label = ResourceStrings.Get(key);
        var text = new TextBlock { Text = value(), MinWidth = 56, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Button StepButton(string icon, int steps, string nameKey)
        {
            var button = new Button { Content = new FontIcon { Glyph = icon, FontSize = 12 }, Width = 32, Height = 32, Padding = new Thickness(0) };
            AutomationProperties.SetName(button, ResourceStrings.Format(nameKey, label));
            button.Click += (_, _) =>
            {
                step(steps);
                text.Text = value();
            };
            return button;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(StepButton("\uE738", -1, "Lyrics_Customise_Less"));
        buttons.Children.Add(text);
        buttons.Children.Add(StepButton("\uE710", 1, "Lyrics_Customise_More"));
        return Row(glyph, label, hintKey is null ? null : ResourceStrings.Get(hintKey), buttons);
    }

    private Grid Toggle(string glyph, string key, bool isOn, Action<bool> set)
    {
        var label = ResourceStrings.Get(key);
        var toggle = new ToggleSwitch { IsOn = isOn, OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return Row(glyph, label, null, toggle);
    }

    // Everyone who made the song, by what they did, then where the lyrics came from.
    private void FillCredits(LyricStyle look)
    {
        credits.Children.Clear();
        credits.Margin = new Thickness(10, 24, 10, 12);
        foreach (var (section, people) in new[] { ("Credits_Performers", state.People.Performers), ("Credits_Writers", state.People.Writers), ("Credits_Production", state.People.Production) })
        {
            if (people.Count == 0) continue;
            var heading = CreditText(look, 12);
            heading.Text = ResourceStrings.Get(section);
            heading.Margin = new Thickness(0, credits.Children.Count == 0 ? 0 : 12, 0, 0);
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
            credits.Children.Add(heading);
            foreach (var person in people) credits.Children.Add(CreatePerson(person, look));
        }
        credits.Children.Add(CreateAttribution(look));
    }

    // A name that opens the person in the player, with their part in the song under it.
    private TextBlock CreatePerson(CreditedPerson person, LyricStyle look)
    {
        var block = CreditText(look, 15);
        var link = new Hyperlink { Foreground = Brush("TextFillColorPrimaryBrush") ?? look.Text, UnderlineStyle = UnderlineStyle.None, FontWeight = FontWeights.SemiBold };
        link.Inlines.Add(new Run { Text = person.Name });
        link.Click += (_, _) => host.ShowPerson(person.Name);
        ToolTipService.SetToolTip(link, ResourceStrings.Format("Credits_Show_Person", person.Name));
        block.Inlines.Add(link);
        block.Inlines.Add(new LineBreak());
        block.Inlines.Add(new Run { Text = string.Join(", ", person.Roles.Select(RoleName)), FontSize = 12 });
        return block;
    }

    // Instruments come by their own names, which are shown as they are.
    private static string RoleName(string role) =>
        ResourceStrings.Get($"Credits_Role_{role}") is { Length: > 0 } name && !name.StartsWith("Credits_Role_", StringComparison.Ordinal) ? name : role;

    private TextBlock CreditText(LyricStyle look, double size) => new()
    {
        FontSize = size,
        Foreground = Brush("TextFillColorSecondaryBrush") ?? look.Text,
        TextAlignment = look.TextAlignment,
        TextWrapping = TextWrapping.Wrap,
    };

    // Where the lyrics came from, after the last line.
    private TextBlock CreateAttribution(LyricStyle look)
    {
        var block = new TextBlock
        {
            Margin = new Thickness(0, credits.Children.Count == 0 ? 0 : 12, 0, 0),
            FontSize = 12,
            Foreground = Brush("TextFillColorSecondaryBrush") ?? look.Text,
            TextAlignment = look.TextAlignment,
            TextWrapping = TextWrapping.Wrap,
        };
        var credit = state.Credit;
        if (credit.Source.Length == 0 && !state.People.FromMusicBrainz) return block;

        void Say(string text) => block.Inlines.Add(new Run { Text = text });
        void Link(string text, string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                Say(text);
                return;
            }
            var link = new Hyperlink { NavigateUri = uri, Foreground = look.Sung };
            link.Inlines.Add(new Run { Text = text });
            block.Inlines.Add(link);
        }

        if (state.People.FromMusicBrainz)
        {
            Say(ResourceStrings.Get("Credits_From_Prefix"));
            Link("MusicBrainz", "https://musicbrainz.org");
            if (credit.Source.Length == 0) return block;
            block.Inlines.Add(new LineBreak());
        }
        Say(ResourceStrings.Get("Lyrics_From_Prefix"));
        switch (credit.Source)
        {
            case LyricsCredit.Unison when credit.VideoId.Length > 0:
                var song = $"https://unison.betterlyrics.org/song/{credit.VideoId}";
                Link(credit.Source, song);
                if (credit.Submitter.Length == 0) break;
                Say(ResourceStrings.Get("Lyrics_Submitted_By_Separator"));
                Link(credit.Submitter, credit.SubmitterKeyId.Length > 0 ? $"https://unison.betterlyrics.org/curator/{credit.SubmitterKeyId}" : song);
                break;
            case LyricsCredit.Lrcmux:
                Link(credit.Source, "https://lrcmux.dev");
                if (credit.SourceName.Length == 0) break;
                Say(" · ");
                Link(credit.SourceName, credit.SourceUrl);
                break;
            default:
                Link(credit.Source, credit.SourceUrl);
                break;
        }
        return block;
    }
}
