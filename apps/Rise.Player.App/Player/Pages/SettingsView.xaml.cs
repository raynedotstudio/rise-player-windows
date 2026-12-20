using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class SettingsView : UserControl
{
    private readonly Action<ElementTheme> onThemeChanged;
    private readonly IPlayerSettings preferences = PlayerSettingsStore.Instance;
    private readonly SettingsViewModel settings;
    private readonly ExtensionCatalogViewModel catalog;
    private readonly SettingsPlaybackPage playbackPage;
    private readonly SettingsPersonalisePage personalisePage;
    private readonly SettingsLibraryPage libraryPage;
    private readonly SettingsExtensionsPage extensionsPage;
    private readonly SettingsAboutPage aboutPage;
    private StackPanel? allPagesPanel;

    public PlayerViewModel ViewModel { get; }

    internal Frame ContentFrame => SettingsFrame;

    public SettingsView(PlayerViewModel viewModel, Action<ElementTheme> onThemeChanged, bool compactSidebar = false, bool showTitle = true)
    {
        ViewModel = viewModel;
        this.onThemeChanged = onThemeChanged;
        InitializeComponent();

        if (compactSidebar)
        {
            SettingsScroll.Margin = new Thickness(0, 8, 0, 0);
            SettingsFrame.Margin = new Thickness(0, -8, 0, 56);
        }

        settings = new SettingsViewModel(viewModel, preferences);
        catalog = new ExtensionCatalogViewModel(viewModel);
        settings.ThemeChanged += theme =>
        {
            RootGrid.RequestedTheme = theme;
            onThemeChanged(theme);
        };
        playbackPage = new SettingsPlaybackPage { ViewModel = viewModel, Settings = settings, Preferences = preferences };
        personalisePage = new SettingsPersonalisePage { ViewModel = viewModel, Settings = settings, Preferences = preferences };
        personalisePage.ThemeChanged += theme =>
        {
            RootGrid.RequestedTheme = theme;
            onThemeChanged(theme);
        };
        personalisePage.SubtitleOptionsRequested += () => ShowSubtitleOptions(1, () => playbackPage.ScrollToSubtitles());
        playbackPage.SubtitleOptionsRequested += () => ShowSubtitleOptions(2, () => personalisePage.ScrollToSubtitles());
        libraryPage = new SettingsLibraryPage { ViewModel = viewModel, Settings = settings, Preferences = preferences };
        extensionsPage = new SettingsExtensionsPage { ViewModel = new ExtensionsSettingsViewModel(catalog), PlayerViewModel = viewModel };
        aboutPage = new SettingsAboutPage();

        SettingsTokenView.ItemsSource = segments;

        ViewModel.ExtensionsReloaded += OnExtensionsReloaded;
        Unloaded += (_, _) => ViewModel.ExtensionsReloaded -= OnExtensionsReloaded;

        RootGrid.RequestedTheme = settings.Theme;
        playbackPage.SetInitializing(true);
        personalisePage.SetInitializing(true);
        libraryPage.SetInitializing(true);
        try
        {
            SyncAllFromState();
        }
        finally
        {
            playbackPage.SetInitializing(false);
            personalisePage.SetInitializing(false);
            libraryPage.SetInitializing(false);
        }
        UpdateComponentStates();
        SettingsTokenView.SelectedItem = segments[0];
        ShowPage(segments[0].Page);
    }

    private void SyncAllFromState()
    {
        playbackPage.SyncFromState();
        personalisePage.SyncFromState();
        libraryPage.SyncFromState();
    }

    private void RefreshExtensionList()
    {
        UpdateComponentStates();
        playbackPage.RefreshLyricsExtensionState();
        personalisePage.RefreshLyricsExtensionState();
    }

    private void OnExtensionsReloaded()
    {
        RefreshExtensionList();
        libraryPage.SyncFromState();
        extensionsPage.Refresh();
    }

    private void OnSettingsTokenViewSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SettingsTokenView.SelectedItem is SettingsSegment segment)
            ShowPage(segment.Page);
    }

    // Opens the Library segment with the library locations expander expanded, so folders can be added there.
    public void ShowLibraryLocations()
    {
        SelectSegment(0);
        ShowPage(0);
        libraryPage.ExpandLibraryLocations();
    }

    // Opens the Library segment with the CD ripping options expander expanded.
    public void ShowCdRippingOptions()
    {
        SelectSegment(0);
        ShowPage(0);
        libraryPage.ExpandCdRipping();
    }

    private void SelectSegment(int page)
    {
        var segment = segments.First(s => s.Page == page);
        if (!ReferenceEquals(SettingsTokenView.SelectedItem, segment))
            SettingsTokenView.SelectedItem = segment;
    }

    private void ShowPage(int page)
    {
        // SelectionChanged can fire during InitializeComponent, before the page fields are assigned.
        if (SettingsFrame is null || libraryPage is null || playbackPage is null || personalisePage is null || aboutPage is null) return;

        SettingsFrame.Content = null;
        allPagesPanel?.Children.Clear();

        UIElement? content;
        if (page == -1)
        {
            allPagesPanel ??= new StackPanel { Spacing = 24 };
            allPagesPanel.Children.Add(libraryPage);
            allPagesPanel.Children.Add(playbackPage);
            allPagesPanel.Children.Add(personalisePage);
            allPagesPanel.Children.Add(RefreshAndReturn(extensionsPage));
            allPagesPanel.Children.Add(aboutPage);
            content = allPagesPanel;
        }
        else
        {
            content = page switch
            {
                0 => libraryPage,
                1 => playbackPage,
                2 => personalisePage,
                3 => aboutPage,
                4 => RefreshAndReturn(extensionsPage),
                _ => null,
            };
        }
        SettingsFrame.Content = content;
        if (content is not null)
            SlidePageUp(content);
    }

    // Fades the page in while sliding it up from slightly below its final position.
    private static void SlidePageUp(UIElement page)
    {
        const double offset = 24;
        var transform = new TranslateTransform { Y = offset };
        page.RenderTransform = transform;
        page.Opacity = 0;

        var duration = new Duration(TimeSpan.FromMilliseconds(250));
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var slide = new DoubleAnimation { From = offset, To = 0, Duration = duration, EasingFunction = easing };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.Y));

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = easing };
        Storyboard.SetTarget(fade, page);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));

        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private static SettingsExtensionsPage RefreshAndReturn(SettingsExtensionsPage page)
    {
        page.Refresh();
        return page;
    }

    // Switches to the target segment and scrolls its subtitle section into view.
    private void ShowSubtitleOptions(int segment, Action scroll)
    {
        SelectSegment(segment);
        scroll();
    }

    // A searchable setting: its localised label, the segment it lives on, and how to scroll to it.
    private sealed record SettingTarget(string LabelKey, int Segment, Func<SettingsView, FrameworkElement> Element)
    {
        public string Label => Strings.Get(LabelKey);
    }

    private readonly SettingsSegment[] segments =
    {
        new(-1, "", "Settings_Segment_All.Content"),
        new(0, "\uEA69", "Settings_Segment_Library.Content"),
        new(1, "\uE768", "Settings_Segment_Playback.Content"),
        new(2, "\uE771", "Settings_Segment_Personalise.Content"),
        new(4, "\uEA86", "Settings_Segment_Extensions.Content"),
        new(3, "\uE946", "Settings_AboutCommand.Label"),
    };

    private static readonly SettingTarget[] searchTargets =
    {
        new("Settings_Theme.Header", 2, v => v.personalisePage.ThemeCombo),
        new("Settings_NoticePosition.Header", 2, v => v.personalisePage.NoticePositionCard.PositionCombo),
        new("Settings_WindowBackground.Header", 2, v => v.personalisePage.WindowBackgroundCombo),
        new("Settings_SectionVisualiser.Header", 2, v => v.personalisePage.VisualiserSection),
        new("Settings_Subtitles.Text", 2, v => v.personalisePage.SubtitlesHeader),
        new("Settings_SubtitleFont.Header", 2, v => v.personalisePage.SubtitleFontCombo),
        new("Settings_Crossfade.Header", 1, v => v.playbackPage.CrossfadeExpander.EnabledToggle),
        new("Settings_AlwaysResume.Header", 0, v => v.libraryPage.AutoResumeToggle),
        new("Settings_ShowRecentMedia.Header", 0, v => v.libraryPage.ShowRecentToggle),
        new("Settings_PlaybackPositionHistory.Header", 0, v => v.libraryPage.PositionHistoryToggle),
        new("Settings_VolumeBoost.Header", 1, v => v.playbackPage.VolumeBoostSlider),
        new("Settings_AutoResize.Header", 1, v => v.playbackPage.AutoResizeCombo),
        new("Settings_AudioDevice.Header", 1, v => v.playbackPage.AudioDeviceCombo),
        new("Settings_EmbedExternalSubtitles.Header", 1, v => v.playbackPage.EmbedExternalSubtitlesToggle),
        new("Settings_LyricsInternet.Header", 1, v => v.playbackPage.LyricsInternetToggle),
        new("Settings_StreamQuality.Header", 1, v => v.playbackPage.StreamQualityCombo),
        new("Settings_SoundProfile.Header", 1, v => v.playbackPage.SoundProfileCombo),
    };

    private void OnSettingsSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var query = sender.Text?.Trim() ?? string.Empty;
        sender.ItemsSource = query.Length == 0
            ? null
            : searchTargets.Where(t => t.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void OnSettingsSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not SettingTarget target) return;
        sender.Text = string.Empty;
        GoToSetting(target);
    }

    private void OnSettingsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var query = args.QueryText?.Trim() ?? string.Empty;
        var match = searchTargets.FirstOrDefault(t => t.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        if (match is null) return;
        sender.Text = string.Empty;
        GoToSetting(match);
    }

    // Switches to the setting's segment, then brings its element into view.
    private void GoToSetting(SettingTarget target)
    {
        // Keep the segment and the shown page in step; ShowPage is the single source of truth for which page is visible.
        SelectSegment(target.Segment);
        ShowPage(target.Segment);
        var element = target.Element(this);
        DispatcherQueue.TryEnqueue(() => element.StartBringIntoView());
    }

    // About is reached only from the overflow menu, so it is not a segment.
    private void OnAboutClick(object sender, RoutedEventArgs e)
    {
        if (SettingsFrame is null || aboutPage is null) return;
        SettingsFrame.Content = aboutPage;
    }

    private void OnFeedbackClick(object sender, RoutedEventArgs e)
        => _ = ExtensionRegistry.OpenLinkAsync(ExtensionRegistry.FeedbackUriRequest);

    private void OnLanguageMenuClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        foreach (var (tag, key) in new[]
        {
            ("en-GB", "Settings_Language_EnGB.Content"),
            ("en-US", "Settings_Language_EnUS.Content"),
            ("es-ES", "Settings_Language_EsES.Content"),
        })
        {
            var item = new ToggleMenuFlyoutItem { Text = Strings.Get(key), Tag = tag, IsChecked = tag == settings.Language };
            item.Click += (s, _) =>
            {
                if (s is ToggleMenuFlyoutItem { Tag: string selected })
                    settings.SetLanguage(selected, Strings.Get(key));
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(sender as FrameworkElement);
    }

    private void OnResetSettingsClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, ConfirmResetAsync);

    private async Task ConfirmResetAsync()
    {
        var confirm = new ContentDialog
        {
            Title = Strings.Get("Settings_ResetConfirm.Title"),
            Content = Strings.Get("Settings_ResetConfirm.Content"),
            PrimaryButtonText = Strings.Get("Settings_ResetConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_ResetConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Close,
            Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = XamlRoot
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
            return;

        ViewModel.Run(ResetAsync);
    }

    private async Task ResetAsync()
    {
        settings.ResetAppearance();

        await ViewModel.ChangeVisualisationCommand.ExecuteAsync(AudioVisualisation.AlbumArt.ToString());
        ViewModel.VisualiserMode = false;
        playbackPage.ResetFromDefaults();
        await personalisePage.ResetLyricsFromDefaultsAsync();
        if (!ViewModel.IsPitchPreserved)
            ViewModel.TogglePreservePitchCommand.Execute(null);
        ViewModel.SelectSoundProfileCommand.Execute(SoundProfile.Flat.ToString());

        SyncAllFromState();
    }

    private void UpdateComponentStates()
    {
        var eqEnabled = PlayerSettingsStore.Instance.IsComponentEnabled("Equaliser");
        var eqInstalled = eqEnabled && ViewModel.IsEqualiserInstalled;
        playbackPage.ApplyComponentStates(eqInstalled);
        personalisePage.ApplyComponentStates(ViewModel.VisualiserExtensionLoaded);
    }
}