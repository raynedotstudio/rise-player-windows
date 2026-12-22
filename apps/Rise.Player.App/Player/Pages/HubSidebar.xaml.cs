using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>
/// The panel that slides in over the right of the content hub with the queue, lyrics, settings or video settings, so
/// they can be used without leaving the library. The queue and lyrics are open or closed for the whole app: moving to
/// now playing with one of them open shows it there.
/// </summary>
public sealed partial class HubSidebar : UserControl
{
    private const double DefaultWidth = 360;
    private const double EdgeGap = 8;

    private readonly PlayerViewModel viewModel;
    private readonly PlayerMenus menus;
    private readonly Action<ElementTheme> onThemeChanged;
    private readonly SettleAnimation motion = new();
    private readonly Dictionary<HubPlayerAction, FrameworkElement> pages = new();
    private QueueView? queueView;
    private SettingsView? settingsView;
    // Settings and video settings, which only this sidebar knows are open.
    private HubPlayerAction? ownPage;
    private HubPlayerAction? shownPage;
    private bool isActive;

    internal HubSidebar(PlayerViewModel viewModel, PlayerMenus menus, Action<ElementTheme> onThemeChanged)
    {
        this.viewModel = viewModel;
        this.menus = menus;
        this.onThemeChanged = onThemeChanged;
        InitializeComponent();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SidebarGrabber.ShowOnHover(Edge, this, RememberWidth);
    }

    /// <summary>Raised when settings open or close here, so the media bar's button can show it.</summary>
    internal event Action<bool>? SettingsShownChanged;

    /// <summary>
    /// Whether the hub is the page on screen. While it is not, the lyrics belong to now playing: an extension gives the
    /// app a single lyrics view, so only one place can hold it.
    /// </summary>
    internal void SetActive(bool active)
    {
        if (isActive == active) return;
        isActive = active;
        if (active)
        {
            Update();
            return;
        }
        ownPage = null;
        ShowPage(null, animate: false);
        if (pages.TryGetValue(HubPlayerAction.Lyrics, out var lyrics)) ((Grid)lyrics).Children.Clear();
    }

    internal void Toggle(HubPlayerAction page)
    {
        switch (page)
        {
            case HubPlayerAction.Queue:
                viewModel.ToggleQueueCommand.Execute(null);
                break;
            case HubPlayerAction.Lyrics:
                if (viewModel.IsMusic) viewModel.ToggleSidebarCommand.Execute(null);
                break;
            default:
                var opening = ownPage != page;
                ownPage = null;
                if (opening)
                {
                    if (viewModel.ShowQueue) viewModel.ToggleQueueCommand.Execute(null);
                    if (viewModel.ShowLyrics) viewModel.ToggleSidebarCommand.Execute(null);
                    ownPage = page;
                }
                Update();
                break;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.ShowQueue) or nameof(PlayerViewModel.ShowLyrics):
                if (viewModel.ShowQueue || viewModel.ShowLyrics) ownPage = null;
                Update();
                break;
            case nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.IsMusic):
                if (!viewModel.HasMedia) ownPage = null;
                Update();
                break;
            case nameof(PlayerViewModel.SidebarElement):
                if (isActive) MountLyrics();
                break;
            case nameof(PlayerViewModel.IsPlaying):
                RunWaveform();
                break;
        }
    }

    private void Update()
    {
        if (!isActive) return;
        HubPlayerAction? wanted = !viewModel.HasMedia ? null
            : ownPage is { } own ? own
            : viewModel.ShowQueue ? HubPlayerAction.Queue
            : viewModel.ShowLyrics && viewModel.IsMusic ? HubPlayerAction.Lyrics
            : null;
        ShowPage(wanted, animate: true);
    }

    private void ShowPage(HubPlayerAction? page, bool animate)
    {
        if (page == shownPage) return;
        var previous = shownPage;
        shownPage = page;
        if (page is null) Close(animate);
        else
        {
            var content = PageFor(page.Value);
            foreach (var other in pages.Values) other.Visibility = (other == content).ToVisibility();
            if (page == HubPlayerAction.Lyrics) MountLyrics();
            if (page == HubPlayerAction.Queue) queueView?.ShowFromTop();
            if (previous is null) Open();
            else HoverAnimation.SlideInX(content);
        }
        RunWaveform();
        if (previous == HubPlayerAction.Settings || page == HubPlayerAction.Settings)
            SettingsShownChanged?.Invoke(page == HubPlayerAction.Settings);
    }

    private void Open()
    {
        var opening = Visibility != Visibility.Visible;
        if (opening) Width = Math.Clamp(PlayerSettingsStore.Instance.LoadSidebarWidth(DefaultWidth), MinWidth, Math.Max(MinWidth, MaxWidth));
        // Still sliding out: come back from there. Otherwise start just outside the window.
        var from = opening ? Width + EdgeGap : motion.Current(Slide, nameof(TranslateTransform.X), 0);
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        Slide.X = 0;
        motion.Start(new SettleAnimation.Track[] { new(Slide, nameof(TranslateTransform.X), from, 0) }, animate: true);
    }

    private void Close(bool animate)
    {
        IsHitTestVisible = false;
        var from = motion.Current(Slide, nameof(TranslateTransform.X), 0);
        var away = ActualWidth + EdgeGap;
        Slide.X = away;
        motion.Start(new SettleAnimation.Track[] { new(Slide, nameof(TranslateTransform.X), from, away) }, animate, () =>
        {
            if (shownPage is null) Visibility = Visibility.Collapsed;
        });
    }

    private void RememberWidth()
    {
        if (shownPage is not null && Width > 0) PlayerSettingsStore.Instance.SaveSidebarWidth(Width);
    }

    private FrameworkElement PageFor(HubPlayerAction page)
    {
        if (pages.TryGetValue(page, out var existing)) return existing;
        var panel = new Grid { Padding = new Thickness(8, 16, 16, 0) };
        switch (page)
        {
            case HubPlayerAction.Queue:
                panel.Padding = default;
                queueView = new QueueView(viewModel, () => menus.QueueNavigation);
                panel.Children.Add(queueView);
                break;
            case HubPlayerAction.Lyrics:
                panel.Padding = new Thickness(0, 8, 4, 0);
                break;
            case HubPlayerAction.Settings:
                settingsView = new SettingsView(viewModel, onThemeChanged, compactSidebar: true, showTitle: false);
                SidebarPanelLook.Fill(panel, settingsView, Strings.Get("Settings_Title.Text"), () => Toggle(HubPlayerAction.Settings));
                break;
            case HubPlayerAction.Video:
                // The controls are taller than a small window.
                var content = new ScrollViewer { Content = VideoEnhancementsFlyout.CreateContent(viewModel) };
                SidebarPanelLook.Fill(panel, content, Strings.Get("Menu_Video_Settings.Text"), () => Toggle(HubPlayerAction.Video));
                break;
        }
        pages[page] = panel;
        Pages.Children.Add(panel);
        return panel;
    }

    private void MountLyrics()
    {
        if (!pages.TryGetValue(HubPlayerAction.Lyrics, out var page)) return;
        var panel = (Grid)page;
        var element = viewModel.SidebarElement;
        if (panel.Children.Count == 1 && panel.Children[0] == element) return;
        panel.Children.Clear();
        if (element is null) return;
        panel.Children.Add(element);
        // It may have last been measured somewhere it could not be seen.
        element.InvalidateMeasure();
    }

    private void RunWaveform() => queueView?.SetWaveformRunning(viewModel.IsPlaying && shownPage == HubPlayerAction.Queue);
}
