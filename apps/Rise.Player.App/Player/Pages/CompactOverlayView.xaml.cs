using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// What the player shows while its window is a compact overlay: the cover, and a few controls that come up under the
/// pointer. A video keeps playing in the page behind.
/// </summary>
public sealed partial class CompactOverlayView : UserControl
{
    // Under this height the title would run into the buttons in the middle.
    private const double MinimumTextHeight = 160;

    private readonly Action showMenu;
    private bool isShown;

    public PlayerViewModel ViewModel { get; }

    public CompactOverlayView(PlayerViewModel viewModel, Action showMenu)
    {
        this.showMenu = showMenu;
        ViewModel = viewModel;
        InitializeComponent();
        foreach (var button in new FrameworkElement[] { ReturnButton, LyricsButton, QueueButton, MoreButton })
        {
            button.Width = TopButtonSize.Width;
            button.Height = TopButtonSize.Height;
        }
        TopButtons.Spacing = TopButtonGap;
        TopButtons.Margin = ReturnButton.Margin = new Thickness(TopButtonGap);
        foreach (var (button, key) in new (FrameworkElement, string)[]
        {
            (ShuffleButton, "Transport_Shuffle.AutomationProperties.Name"),
            (LyricsButton, "Transport_Lyrics.AutomationProperties.Name"), (QueueButton, "Transport_Queue.AutomationProperties.Name"),
            (MoreButton, "Transport_NowPlayingOptions.AutomationProperties.Name"),
            (ReturnButton, "CompactOverlay_Return"), (PreviousButton, "Transport_Previous.AutomationProperties.Name"),
            (NextButton, "Transport_Next.AutomationProperties.Name"), (SkipBackButton, "Transport_SeekBack.AutomationProperties.Name"),
            (SkipForwardButton, "Transport_SeekForward.AutomationProperties.Name"),
        })
        {
            var label = Strings.Get(key);
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
        PlayButtonBounce.Apply(PlayButton);
        ShowShade();
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
    }

    /// <summary>Whether the user wants a control here.</summary>
    public Visibility Shows(string setting) => PlayerSettingsStore.Instance.IsOn(setting).ToVisibility();

    /// <summary>For a control that is not always there: it also has to be wanted by the user.</summary>
    public Visibility When(Visibility usual, string setting) => usual == Visibility.Visible ? Shows(setting) : usual;

    /// <inheritdoc cref="When" />
    public Visibility WhenTrue(bool usual, string setting) => usual ? Shows(setting) : Visibility.Collapsed;

    /// <summary>The size of each button along the top. They lie in the part the window is dragged by.</summary>
    internal static Windows.Foundation.Size TopButtonSize => new(36, 36);

    /// <summary>The room around each of them.</summary>
    internal const double TopButtonGap = 4;

    /// <summary>How many of them there can be at the top left.</summary>
    internal const int LeftButtonCount = 3;

    /// <summary>What the menu, and the flyouts opened from it, are placed at.</summary>
    internal FrameworkElement MenuAnchor => MoreButton;

    /// <summary>The room the controls take at the bottom, which subtitles keep clear of.</summary>
    internal double BottomHeight => BottomPanel.ActualHeight;

    internal bool IsCoverLoaded => Cover.HasLoaded;

    internal bool IsScrubbing => SeekBar.IsScrubbing;

    internal void FocusPlayPause() => PlayButton.Focus(FocusState.Keyboard);

    internal void ShowControls(bool show)
    {
        if (isShown == show) return;
        isShown = show;
        Chrome.IsHitTestVisible = show;
        if (show)
        {
            Chrome.Visibility = Visibility.Visible;
            HoverAnimation.FadeIn(Chrome);
            return;
        }
        HoverAnimation.FadeOut(Chrome, () => { if (!isShown) Chrome.Visibility = Visibility.Collapsed; });
    }

    internal void Close()
    {
        PlayerSettingsStore.Instance.Changed -= OnSettingChanged;
        Bindings.StopTracking();
    }

    private void OnSettingChanged(string key)
    {
        if (!key.StartsWith("PopOut.", StringComparison.Ordinal)) return;
        Bindings.Update();
        ShowShade();
        ShowTrackText(ActualHeight);
    }

    private void ShowShade()
    {
        var shade = PlayerSettingsStore.Instance.Choice(SettingKey.PopOutShade);
        Shade.Opacity = shade == "Light" ? 0.6 : 1;
        DarkShade.Visibility = (shade == "Dark").ToVisibility();
    }

    private void ShowTrackText(double height) =>
        TrackText.Visibility = height >= MinimumTextHeight ? Shows(SettingKey.PopOutTrackText) : Visibility.Collapsed;

    private void OnMoreClick(object sender, RoutedEventArgs args) => showMenu();

    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // The window is square for music. Rounded to whole pixels it can be off by one, which the cover fills.
        Cover.Width = Cover.Height = Math.Max(args.NewSize.Width, args.NewSize.Height);
        ShowTrackText(args.NewSize.Height);
    }
}
