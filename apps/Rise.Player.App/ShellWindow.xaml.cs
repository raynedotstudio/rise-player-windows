using Rise.Library.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Rise.App.Player.Helpers;
using Windows.ApplicationModel.DataTransfer;

namespace Rise.App;

public sealed partial class ShellWindow : Window
{
    private readonly PlayerPage playerPage;
    private ContentHubView? contentHub;
    private StandaloneHomePage? homePage;
    private WelcomePage? welcomePage;
    private readonly DispatcherQueueTimer filesDragLeft;
    private bool contentHubOpen;
    private bool nowPlayingOpen;
    private bool nowPlayingFromHub;
    private SettingsView? inShellSettingsView;
    private Grid? inShellSettingsHost;
    private bool inShellSettingsOpen;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer captionTimer;
    private bool titleHidden;
    private AppWindowPresenter? windowedPresenter;
    private bool streamDialogOpen;
    private bool startupComplete;
    private bool homeExiting;
    private bool pageAnimating;
    private bool noticeAtBottom;
    private Rise.App.Player.Services.WindowsMediaControls? mediaControls;
    public PlayerViewModel ViewModel { get; }
    private readonly UpdateViewModel updates;

    public ShellWindow()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var streaming = StreamingService.Instance;
        InitializeComponent();
        Title = AppIdentity.Name;
        var playback = new MpvPlaybackService(streaming);
        IStreamingPlayback[] streamingPlayback =
        [
            new AppleMusicPlaybackService(),
            new SpotifyPlaybackService(),
        ];
        ViewModel = new PlayerViewModel(playback, new WindowsFilePicker(handle), new WindowsFolderPicker(handle), new UiDispatcher(DispatcherQueue), new WindowsClipboardImage(),
            streaming, streamingPlayback);
        SongRowControl.Considered += song => { if (song.Paths.Count > 0) ViewModel.PrepareFirst(song.Paths[0]); };
        StreamingSessionStore.Start();
        ExploreSource.Start(new UiDispatcher(DispatcherQueue));
        StreamingLibraryStore.StatusChanged += OnStreamingLibraryStatusChanged;
        StreamingLibraryStore.Start(new UiDispatcher(DispatcherQueue));
        FavouritesStore.Start(new UiDispatcher(DispatcherQueue));
        updates = new UpdateViewModel(ViewModel);
        updates.AppUpdateAvailable += OnAppUpdateAvailable;
        updates.ExtensionUpdatesAvailable += OnExtensionUpdatesAvailable;
        updates.ExtensionUpdatesCleared += OnExtensionUpdatesCleared;
        SetNoticeAtBottom(PlayerSettingsStore.Instance.NoticeAtBottom);
        PlayerSettingsStore.Instance.NoticePositionChanged += atBottom => DispatcherQueue.TryEnqueue(() => SetNoticeAtBottom(atBottom));
        playerPage = new PlayerPage(ViewModel, handle);
        WindowBackdropService.Apply(this, WindowBackground);
        playerPage.PinnedBackdropChanged += MakeRoomForSidebar;
        playerPage.CompactPanelArranged += MakeRoomForCompactPanel;
        DialogTheme.Showing += LeaveCompactOverlay;
        playerPage.HubPanelRequested += page => contentHub?.ToggleSidebar(page);
        playerPage.Menus.SetHubNavigation(
            () => contentHubOpen && !inShellSettingsOpen,
            item => { if (nowPlayingOpen) HideNowPlaying(); EnsureContentHub().ShowAlbumOf(item); },
            item => { if (nowPlayingOpen) HideNowPlaying(); EnsureContentHub().ShowArtistOf(item); });
        ViewModel.PersonRequested += (_, name) =>
        {
            if (nowPlayingOpen) HideNowPlaying();
            if (!contentHubOpen || inShellSettingsOpen)
            {
                inShellSettingsOpen = false;
                OpenContentHub();
            }
            EnsureContentHub().ShowPerson(name);
        };
        PlayerSettingsStore.Instance.HubMaterialChanged += OnHubMaterialChanged;
        OpenMenuButton.Flyout = playerPage.OpenFlyout;
        playerPage.AttachRenderer(playback);
        playerPage.ControlsRevealedChanged += OnControlsRevealedChanged;
        ViewModel.FullScreenRequested += OnFullScreenRequested;
        ViewModel.CompactOverlayRequested += OnCompactOverlayRequested;
        ViewModel.StreamRequested += OnStreamRequested;
        ViewModel.WaitForDiscRequested += async (_, dvd) => await playerPage.ShowWaitForDiscDialogAsync(dvd, WindowLayout.XamlRoot);
        ViewModel.AudioCdOpening += OnAudioCdOpening;
        ViewModel.AudioCdOpened += OnAudioCdOpened;
        ViewModel.AudioCdUnavailable += OnAudioCdUnavailable;
        ViewModel.SettingsRequested += OnSettingsRequested;
        ViewModel.LyricsSettingsRequested += OnLyricsSettingsRequested;
        ViewModel.VideoSizeReady += OnVideoSizeReady;
        mediaControls = TryCreateMediaControls(handle);
        if (mediaControls != null)
        {
            mediaControls.CommandRequested += (_, command) => DispatcherQueue.TryEnqueue(async () => await ViewModel.HandleTransportCommandAsync(command));
            ViewModel.TransportStateChanged += (_, _) => UpdateMediaControls();
        }
        WindowLayout.RequestedTheme = PlayerSettingsStore.Instance.Theme;
        filesDragLeft = DispatcherQueue.CreateTimer();
        filesDragLeft.Interval = TimeSpan.FromMilliseconds(120);
        filesDragLeft.IsRepeating = false;
        filesDragLeft.Tick += (_, _) => FilesDropPrompt.Hide();
        PlayerSettingsStore.Instance.AppThemeChanged += OnAppThemeChanged;
        WindowLayout.ActualThemeChanged += OnWindowActualThemeChanged;
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        limitOverlaySize = LimitOverlaySize;
        PlayerTitleBar.Window = this;
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "App", "App.ico");
        if (System.IO.File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);
        var savedSize = PlayerSettingsStore.Instance.Choice(SettingKey.WindowOpenAs) == "Default" ? null : PlayerSettingsStore.Instance.WindowSize;
        AppWindow.Resize(savedSize is { } size
            ? new Windows.Graphics.SizeInt32(size.Width, size.Height)
            : new Windows.Graphics.SizeInt32(1200, 820));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)ResponsiveLayout.MinimumWindowWidth;
            presenter.PreferredMinimumHeight = (int)ResponsiveLayout.MinimumWindowHeight;
        }
        KeepOnTop();
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
        ViewModel.PropertyChanged += OnPlayerChanged;
        ViewModel.PropertyChanged += OnNotificationChanged;
        PageHost.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
        captionTimer = DispatcherQueue.CreateTimer();
        captionTimer.Interval = System.TimeSpan.FromMilliseconds(250);
        captionTimer.Tick += (_, _) => UpdateTitleBarVisibility();
        ShowPage();
        VisibilityChanged += (_, args) => UpdateWindowActiveState(args.Visible);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) MemoryTrimmer.OnLeftFront();
        };
        Closed += OnClosed;
    }

    private void OnSettingChanged(string key)
    {
        switch (key)
        {
            case SettingKey.WindowOnTop:
                KeepOnTop();
                break;
            case SettingKey.WindowSongInTitle:
                UpdateWindowTitle();
                break;
            case SettingKey.LibraryReadingNotice:
                OnStreamingLibraryStatusChanged(null, EventArgs.Empty);
                break;
            case SettingKey.PopOutOnTop or SettingKey.PopOutSize or SettingKey.PopOutPlace or SettingKey.PopOutKeepControls when ViewModel.IsCompactOverlay:
                ChangeCompactOverlay(key);
                break;
        }
    }

    // Full screen has a presenter of its own, and the window's comes back afterwards as it was.
    private void KeepOnTop()
    {
        if ((windowedPresenter ?? AppWindow.Presenter) is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = PlayerSettingsStore.Instance.IsOn(ViewModel.IsCompactOverlay ? SettingKey.PopOutOnTop : SettingKey.WindowOnTop);
    }

    // The name on the taskbar and in Alt+Tab.
    private void UpdateWindowTitle()
    {
        var playing = PlayerSettingsStore.Instance.IsOn(SettingKey.WindowSongInTitle) && ViewModel.HasMedia ? ViewModel.Properties : null;
        var title = string.IsNullOrWhiteSpace(playing?.Title) ? AppIdentity.Name
            : string.IsNullOrWhiteSpace(playing.Artist) ? playing.Title
            : $"{playing.Title} \u2013 {playing.Artist}";
        if (Title != title) Title = title;
    }

    private bool pausedByMinimising;

    // Starts again when the window comes back, but only what this stopped.
    private void PauseWhileMinimised()
    {
        var isMinimised = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (!isMinimised)
        {
            if (pausedByMinimising && !ViewModel.IsPlaying) ViewModel.TogglePauseCommand.Execute(null);
            pausedByMinimising = false;
            return;
        }
        if (!ViewModel.IsPlaying || pausedByMinimising) return;
        var when = PlayerSettingsStore.Instance.Choice(SettingKey.PlayerPauseMinimised);
        if (!WindowRules.PausesMinimised(when, ViewModel.Properties?.IsVideo == true)) return;
        pausedByMinimising = true;
        ViewModel.TogglePauseCommand.Execute(null);
    }

    private void OnAudioCdOpening(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (nowPlayingOpen) HideNowPlaying();
        EnsureContentHub().ShowAudioCdPage();
        OpenContentHub();
    });

    private void OnAudioCdOpened(object? sender, AudioCdDisc disc) =>
        DispatcherQueue.TryEnqueue(() => EnsureContentHub().SetAudioCd(disc));

    private void OnAudioCdUnavailable(object? sender, string message) =>
        DispatcherQueue.TryEnqueue(() => EnsureContentHub().SetAudioCdUnavailable(message));

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs args)
    {
        // The last song's cover, or the last video's frames, can go.
        if (args.PropertyName == nameof(PlayerViewModel.Properties)) MemoryTrimmer.TrimSoon();
        if (args.PropertyName == nameof(PlayerViewModel.HasMedia) && ViewModel.HasMedia)
            inShellSettingsOpen = false;
        // The menu of a disc needs the whole window, so the player comes up as soon as the disc is found.
        if (args.PropertyName == nameof(PlayerViewModel.IsOpeningVideoDisc) && contentHubOpen)
        {
            if (ViewModel.IsOpeningVideoDisc) ShowNowPlaying();
            else if (!ViewModel.HasMedia) HideNowPlaying();
        }

        if (args.PropertyName is nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.Properties))
        {
            UpdateMediaControls();
            UpdateWindowTitle();
        }
        if (args.PropertyName is nameof(PlayerViewModel.Properties) or nameof(PlayerViewModel.VideoAspect)) FitCompactOverlay();

        if (args.PropertyName is nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.IsImmersive)
            or nameof(PlayerViewModel.IsVisualising) or nameof(PlayerViewModel.Properties)
            or nameof(PlayerViewModel.VisualiserMode)
            or nameof(PlayerViewModel.IsBusy)) ShowPage();
    }

    private void OnNotificationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PlayerViewModel.Error) or nameof(PlayerViewModel.StatusMessage) or nameof(PlayerViewModel.RestartPending) or nameof(PlayerViewModel.ResumeOfferMs))
            UpdateNotificationBanner();
    }

    private void OnCopyNoticeClick(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).Tag is not NoticeItem notice) return;
        _ = ShareService.CopyTextAsync(notice.CopyText);
    }

    private void OnNoticeActionClick(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).Tag is not NoticeItem notice) return;
        switch (notice.Action)
        {
            case NoticeAction.OpenExtensions:
                OpenShellSettings();
                break;
            case NoticeAction.Restart:
                ViewModel.Run(async () =>
                {
                    if (await ContentHubView.ConfirmLeaveDeviceAsync()) Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
                });
                break;
            case NoticeAction.Resume:
                ViewModel.AcceptResumeOffer();
                break;
        }
    }

    // Dismisses one notice. The matching source is cleared so the notice does not come back on the next refresh.
    private void OnNoticeDismissClick(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).Tag is not NoticeItem notice) return;
        DismissNoticeCard(notice, (DependencyObject)sender);
    }

    private void DismissNoticeCard(NoticeItem notice, DependencyObject? origin = null)
    {
        if (notice.IsDismissing) return;
        notice.IsDismissing = true;

        // Slide the card out first; the source is cleared when the animation completes.
        var card = origin != null ? FindNoticeCard(origin) : FindNoticeCardFor(notice);
        if (card == null)
        {
            ClearNoticeSource(notice);
            return;
        }

        card.IsHitTestVisible = false;
        var transform = new TranslateTransform();
        card.RenderTransform = transform;
        var duration = new Duration(System.TimeSpan.FromMilliseconds(180));
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var sb = new Storyboard();
        var slide = new DoubleAnimation { From = 0, To = NoticeOffset(-40), Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "Y");
        sb.Children.Add(slide);
        var fade = new DoubleAnimation { From = 1, To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, card);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        sb.Completed += (_, _) => ClearNoticeSource(notice);
        sb.Play();
    }

    // Auto-dismiss: a shared timer fills each notice's bar, and the notice closes with the same animation as its X button.
    private DispatcherQueueTimer? noticeTimer;
    private DateTime noticeLastTick;

    private void StartNoticeTimer()
    {
        noticeTimer ??= CreateNoticeTimer();
        noticeLastTick = DateTime.UtcNow;
        if (!noticeTimer.IsRunning) noticeTimer.Start();
    }

    private void StopNoticeTimer() => noticeTimer?.Stop();

    private DispatcherQueueTimer CreateNoticeTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.Tick += (_, _) => TickNotices();
        return timer;
    }

    private void TickNotices()
    {
        var now = DateTime.UtcNow;
        var elapsed = now - noticeLastTick;
        noticeLastTick = now;
        var timeoutMs = PlayerSettingsStore.Instance.NoticeTimeoutSeconds * 1000.0;
        if (timeoutMs <= 0 || NotificationList is not { ItemsSource: List<NoticeItem> items })
        {
            StopNoticeTimer();
            return;
        }

        var anyRunning = false;
        foreach (var item in items.ToList())
        {
            if (item.IsWorking || item.ShowProgress != Visibility.Visible || item.IsPaused || item.IsDismissing) continue;
            anyRunning = true;
            item.Progress = Math.Min(100, item.Progress + elapsed.TotalMilliseconds / timeoutMs * 100);
            if (item.Progress >= 100) DismissNoticeCard(item);
        }

        if (!anyRunning) StopNoticeTimer();
    }

    private void OnNoticeCardPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is NoticeItem notice) notice.IsPaused = true;
    }

    private void OnNoticeCardPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is not NoticeItem notice) return;
        notice.IsPaused = false;
        if (notice.ShowProgress == Visibility.Visible) StartNoticeTimer();
    }

    // Vertical offset for slide animations: the notice moves away from its edge (up when at the top, down at the bottom).
    private int NoticeOffset(int distance) => noticeAtBottom ? -distance : distance;

    /// <summary>Moves the notice bar to the bottom or top of the window.</summary>
    public void SetNoticeAtBottom(bool atBottom)
    {
        noticeAtBottom = atBottom;
        if (NotificationList is null) return;
        NotificationList.VerticalAlignment = atBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        if (ViewModel?.IsCompactOverlay == true)
        {
            NotificationList.Margin = new Thickness(8, 40, 8, 8);
            return;
        }
        NotificationList.Margin = atBottom ? new Thickness(48, 0, 48, 56) : new Thickness(48, 56, 48, 0);
    }

    private void ClearNoticeSource(NoticeItem notice)
    {
        if (ReferenceEquals(notice, noticeError)) ViewModel.Error = "";
        if (ReferenceEquals(notice, noticeStatus))
        {
            ViewModel.StatusMessage = "";
            ViewModel.IsExtensionNotice = false;
        }
        if (ReferenceEquals(notice, noticeRestart)) ViewModel.RestartPending = false;
        if (ReferenceEquals(notice, noticeResume)) ViewModel.DismissResumeOffer();
        if (ReferenceEquals(notice, noticeReading))
        {
            // Closing it while the library is still being read keeps it closed until the next read.
            readingDismissed = StreamingLibraryStore.Status.IsReading;
            noticeReading = null;
            UpdateNotificationBanner();
        }
    }

    private FrameworkElement? FindNoticeCardFor(NoticeItem notice)
    {
        if (NotificationList is null) return null;
        for (var i = 0; i < NotificationList.Items.Count; i++)
        {
            if (NotificationList.ContainerFromIndex(i) is not FrameworkElement container) continue;
            if (container.DataContext == notice) return FindDescendantCard(container);
        }
        return null;
    }

    private static FrameworkElement? FindDescendantCard(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Border { DataContext: NoticeItem } border) return border;
            if (FindDescendantCard(child) is { } found) return found;
        }
        return null;
    }

    // The card is the item-level Border whose DataContext is the clicked notice.
    private static FrameworkElement? FindNoticeCard(DependencyObject child)
    {
        DependencyObject? current = child;
        while (current != null)
        {
            if (current is Border { DataContext: NoticeItem } border) return border;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // Current card for each notice source, so dismissing one card clears only its own source.
    private NoticeItem? noticeError;
    private NoticeItem? noticeStatus;
    private NoticeItem? noticeRestart;
    private NoticeItem? noticeResume;
    private NoticeItem? noticeReading;
    private bool readingDismissed;

    // Reading a streaming library takes a while, and its songs only show up at the end.
    private void OnStreamingLibraryStatusChanged(object? sender, EventArgs args)
    {
        var status = StreamingLibraryStore.Status;
        if (!status.IsReading || status.Provider is null || !PlayerSettingsStore.Instance.IsOn(SettingKey.LibraryReadingNotice))
        {
            readingDismissed = false;
            if (noticeReading is not null) DismissNoticeCard(noticeReading);
            return;
        }
        if (readingDismissed) return;

        // A notice still sliding out belongs to the read before this one.
        var isNew = noticeReading is null || noticeReading.IsDismissing;
        if (isNew) noticeReading = new NoticeItem(Strings.Get("Ui_Notice.Text"), status.ReadingText(), "", null, showTitle: false, isWorking: true);
        noticeReading!.Body = status.ReadingText();
        noticeReading.IsIndeterminate = status.Total <= 0;
        noticeReading.Progress = status.Total > 0 ? Math.Min(100, status.SongCount * 100.0 / status.Total) : 0;
        if (isNew) UpdateNotificationBanner();
    }

    private static string FormatResumeTime(long milliseconds) => PlaybackTiming.FormatTime(milliseconds);

    private void UpdateNotificationBanner()
    {
        var resumeMs = ViewModel.ResumeOfferMs;
        var shown = WindowRules.Notices(new(!string.IsNullOrWhiteSpace(ViewModel.Error), !string.IsNullOrWhiteSpace(ViewModel.StatusMessage),
            ViewModel.RestartPending, resumeMs > 0, noticeReading is not null, Math.Max(0, PlayerSettingsStore.Instance.NoticeTimeoutSeconds)));
        bool Has(NoticeKind kind) => shown.Any(notice => notice.Kind == kind);

        var brushCritical = LibraryHubController.ThemeBrush(WindowLayout.ActualTheme, "SystemFillColorCriticalBrush");
        var brushPrimary = LibraryHubController.ThemeBrush(WindowLayout.ActualTheme, "TextFillColorPrimaryBrush");

        noticeError = Has(NoticeKind.Error)
            ? new NoticeItem(Strings.Get("Ui_Error_Title.Text"), ViewModel.Error, "\uE783", brushCritical, isError: true)
            : null;

        noticeStatus = null;
        if (Has(NoticeKind.Status))
        {
            var extension = ViewModel.IsExtensionNotice;
            noticeStatus = new NoticeItem(
                Strings.Get("Ui_Notice.Text"),
                ViewModel.StatusMessage,
                extension ? ViewModel.ExtensionNoticeGlyph : (ViewModel.StatusNoticeGlyph ?? "\uE946"),
                brushPrimary,
                extension ? NoticeAction.OpenExtensions : NoticeAction.None,
                showTitle: false,
                image: extension ? Rise.App.Player.Extensions.ExtensionIcons.FromPath(ViewModel.ExtensionNoticeIconPath) : null);
        }

        noticeRestart = Has(NoticeKind.Restart)
            ? new NoticeItem(Strings.Get("Ui_Notice.Text"), Strings.Get("Settings_Language_RestartButton.Content"), "\uE72C", brushPrimary, NoticeAction.Restart, showTitle: false)
            : null;

        noticeResume = Has(NoticeKind.Resume)
            ? new NoticeItem(Strings.Get("Ui_Notice.Text"), Strings.Format("Ui_Resume_Body.Text", FormatResumeTime(resumeMs)), "\uE768", brushPrimary, NoticeAction.Resume, showTitle: false)
            : null;

        var items = shown.Select(notice => notice.Kind switch
        {
            NoticeKind.Error => noticeError,
            NoticeKind.Status => noticeStatus,
            NoticeKind.Restart => noticeRestart,
            NoticeKind.Resume => noticeResume,
            _ => noticeReading,
        }).OfType<NoticeItem>().ToList();

        if (items.Count == 0)
        {
            StopNoticeTimer();
            if (NotificationList is not { Visibility: Visibility.Visible } list) return;
            list.Visibility = Visibility.Collapsed;
            list.ItemsSource = null;
            return;
        }

        foreach (var (item, notice) in items.Zip(shown))
        {
            item.ShowProgress = item.IsWorking || notice.IsTimed ? Visibility.Visible : Visibility.Collapsed;
            if (!item.IsWorking) item.Progress = 0;
        }

        NotificationList.ItemsSource = items;
        if (items.Any(i => !i.IsWorking && i.ShowProgress == Visibility.Visible)) StartNoticeTimer();
        var wasCollapsed = NotificationList.Visibility != Visibility.Visible;
        NotificationList.Visibility = Visibility.Visible;
        if (wasCollapsed)
        {
            NotificationList.Opacity = 0;
            NotificationListTransform.Y = NoticeOffset(-18);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = new Duration(System.TimeSpan.FromMilliseconds(220));
            var sb = new Storyboard();
            var op = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(op, NotificationList);
            Storyboard.SetTargetProperty(op, "Opacity");
            sb.Children.Add(op);
            var ty = new DoubleAnimation { From = NoticeOffset(-18), To = 0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(ty, NotificationListTransform);
            Storyboard.SetTargetProperty(ty, "Y");
            sb.Children.Add(ty);
            sb.Play();
        }
    }

    /// <summary>Called once launch routing (including any open-with media) has been started.</summary>
    /// <param name="opensHub">Whether the hub opens next.</param>
    public void CompleteStartup(bool opensHub = false)
    {
        hubOpening = opensHub;
        if (PlayerSettingsStore.Instance.Choice(SettingKey.WindowOpenAs) == "Maximised" && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();
        startupComplete = true;
        ShowPage();
        if (PlayerSettingsStore.Instance.IsOn(SettingKey.AppCheckForUpdates)) updates.Start();
    }

    private void OnAppUpdateAvailable(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        var dialog = EnsureAppUpdateDialog();
        dialog.Title = Strings.Get("Ui_AppUpdate_Title.Text");
        dialog.PrimaryButtonText = Strings.Get("Ui_AppUpdate_Open.Text");
        dialog.CloseButtonText = Strings.Get("Ui_Update_Later.Text");
        AppUpdateMessage.Text = Strings.Format("Ui_AppUpdate_Body.Text", updates.AppUpdateVersion ?? "");
        dialog.XamlRoot = WindowLayout.XamlRoot;
        _ = dialog.ShowInAppThemeAsync();
    });

    private void OnAppUpdateOpenClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (updates.AppUpdateUrl is { } page) RiseDesktop.OpenLink(page);
    }

    private void OnExtensionUpdatesAvailable(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        var dialog = EnsureExtensionUpdateDialog();
        ExtensionUpdateList.ItemsSource = updates.PendingUpdates;
        dialog.Title = Strings.Get("Ui_Update_Title.Text");
        ExtensionUpdateMessage.Text = Strings.Get("Ui_Update_Body.Text");
        dialog.PrimaryButtonText = Strings.Get("Ui_Update_All.Text");
        dialog.CloseButtonText = Strings.Get("Ui_Update_Later.Text");
        dialog.XamlRoot = WindowLayout.XamlRoot;
        _ = dialog.ShowInAppThemeAsync();
    });

    private void OnExtensionUpdatesCleared(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => ExtensionUpdateDialog?.Hide());

    private ContentDialog EnsureAppUpdateDialog() => AppUpdateDialog ?? (ContentDialog)WindowLayout.FindName(nameof(AppUpdateDialog));

    private ContentDialog EnsureExtensionUpdateDialog() => ExtensionUpdateDialog ?? (ContentDialog)WindowLayout.FindName(nameof(ExtensionUpdateDialog));

    private ContentDialog EnsureStreamDialog() => StreamDialog ?? (ContentDialog)WindowLayout.FindName(nameof(StreamDialog));

    private async void OnUpdateAllClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await ErrorDialog.Guard(WindowLayout.XamlRoot, updates.UpdateAllAsync);
    }

    private async void OnUpdateOneClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: ExtensionUpdateItem item })
            await ErrorDialog.Guard(WindowLayout.XamlRoot, () => updates.UpdateOneAsync(item));
    }

    private void OnBackButtonClick(object sender, RoutedEventArgs e)
    {
        if (nowPlayingOpen)
        {
            HideNowPlaying();
            return;
        }

        if (inShellSettingsOpen)
        {
            inShellSettingsOpen = false;
            ShowPage();
            return;
        }

        if (contentHubOpen && !ViewModel.HasMedia)
        {
            CloseContentHub();
            return;
        }

        ViewModel.CloseMediaCommand.Execute(null);
    }

    // The hub is part of this window: it replaces the page host while open and keeps its state between visits.
    private void OpenContentHub()
    {
        EnsureContentHub();
        contentHubOpen = true;
        hubOpening = false;
        _ = ViewModel.RefreshDiscAvailabilityAsync();
        ShowPage();
    }

    private ContentHubView EnsureContentHub()
    {
        if (contentHub is not null) return contentHub;
        contentHub = new ContentHubView(ViewModel, PlayerSettingsStore.Instance, playerPage.Menus, theme => WindowLayout.RequestedTheme = theme);
        contentHub.PinnedBackdropChanged += MakeRoomForSidebar;
        contentHub.NowPlayingRequested += (_, _) => ShowNowPlaying();
        contentHub.TitleBarWindow = this;
        ContentHubHost.Content = contentHub;
        return contentHub;
    }

    private StandaloneHomePage EnsureHomePage()
    {
        if (homePage is not null) return homePage;
        homePage = new StandaloneHomePage(ViewModel, PlayerSettingsStore.Instance);
        homePage.SettingsRequested += (_, _) => OpenShellSettings();
        homePage.ContentHubRequested += (_, _) => OpenContentHub();
        homePage.ShowAlbumRequested += (_, item) => { OpenContentHub(); EnsureContentHub().ShowAlbumOf(item); };
        homePage.ShowArtistRequested += (_, item) => { OpenContentHub(); EnsureContentHub().ShowArtistOf(item); };
        return homePage;
    }

    // The hub has a home page of its own, so this one is only kept while the hub is closed.
    private void CloseHomePage()
    {
        if (homePage is null || homeExiting || pageAnimating) return;
        if (ReferenceEquals(PageHost.Content, homePage)) PageHost.Content = LoadingRing;
        homePage.Close();
        homePage = null;
    }

    private WelcomePage EnsureWelcomePage()
    {
        if (welcomePage is not null) return welcomePage;
        welcomePage = new WelcomePage(ViewModel);
        welcomePage.Finished += (_, _) =>
        {
            // Setup runs once, so its page is let go.
            welcomePage = null;
            if (PlayerSettingsStore.Instance.StartInContentHub) OpenContentHub();
            else ShowPage();
        };
        return welcomePage;
    }

    private void CloseContentHub()
    {
        contentHubOpen = false;
        ShowPage();
    }

    // Set while the hub is about to open, so that no other page is made only to be covered.
    private bool hubOpening;

    internal void OpenContentHubAtStartup() => DispatcherQueue.TryEnqueue(OpenContentHub);

    // Now playing slides the shared player over the whole window, including the hub.
    private void ShowNowPlaying()
    {
        if (nowPlayingOpen) return;
        nowPlayingOpen = true;
        nowPlayingFromHub = contentHubOpen && !inShellSettingsOpen;
        UpdateBackIcon();
        contentHub?.Suspend();
        RestingList.SetCovered(contentHub);
        if (nowPlayingFromHub && contentHub is not null)
        {
            // The player comes up over the bar as it goes, rather than waiting for it.
            contentHub.SlideMediaBarOut();
        }
        BeginNowPlayingOpen();
    }

    private void BeginNowPlayingOpen()
    {
        // The player has a single parent, so it is detached from PageHost before it moves into the overlay.
        if (ReferenceEquals(PageHost.Content, playerPage)) PageHost.Content = null;
        NowPlayingHost.Content = playerPage;
        HandOverSidebar();
        NowPlayingBackdrop.SystemBackdrop ??= WindowBackdropService.Create();
        NowPlayingOverlay.Visibility = Visibility.Visible;
        UpdatePlayerTitleBarVisibility();
        AnimateNowPlayingOpen();
        playerPage.AnimateCenterEntrance();
    }


    private Microsoft.UI.Xaml.Media.Animation.Storyboard? nowPlayingStoryboard;

    private void HideNowPlaying()
    {
        if (!nowPlayingOpen) return;
        SetCompactOverlay(false);
        // That can have gone back to the hub already.
        if (!nowPlayingOpen) return;
        LeaveNowPlaying();
        nowPlayingStoryboard?.Stop();
        var slideDistance = Math.Max(140, Math.Min(WindowLayout.ActualHeight * 0.28, 220));
        var duration = new Duration(System.TimeSpan.FromMilliseconds(250));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn };
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.TranslateY), 0, slideDistance, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.ScaleX), 1, 0.92, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.ScaleY), 1, 0.92, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlay, nameof(UIElement.Opacity), NowPlayingOverlay.Opacity, 0, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(PlayerTitleBarTransform, nameof(TranslateTransform.Y), 0, slideDistance, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(PlayerTitleBarHost, nameof(UIElement.Opacity), PlayerTitleBarHost.Opacity, 0, duration, ease));
        nowPlayingStoryboard = storyboard;
        playerPage.AnimateCenterExit();
        storyboard.Completed += (_, _) =>
        {
            if (nowPlayingStoryboard != storyboard) return;
            nowPlayingStoryboard = null;
            if (!nowPlayingOpen) RemoveNowPlaying();
        };
        storyboard.Play();
    }

    // Nothing of the hub can be seen once now playing has slid over it. WinUI goes on keeping everything it takes to draw
    // it until it is collapsed.
    private bool hubCovered;

    private void CoverHub(bool covered)
    {
        hubCovered = covered;
        if (contentHubOpen && !inShellSettingsOpen) ContentHubHost.Visibility = (!covered).ToVisibility();
        // What draws the side that is out of sight has just been let go of.
        MemoryTrimmer.TrimSoon();
    }

    private void LeaveNowPlaying()
    {
        CoverHub(false);
        nowPlayingOpen = false;
        nowPlayingFromHub = false;
        // The hub comes into view as the player slides away, so its lists are filled before that starts.
        if (contentHubOpen && !inShellSettingsOpen) RestingList.SetCovered(null);
        UpdateBackIcon();
        // The hub needs its whole background as it comes into view.
        MakeRoomForSidebar(0);
        nowPlayingStoryboard?.Stop();
    }

    private void RemoveNowPlaying()
    {
        NowPlayingOverlay.Visibility = Visibility.Collapsed;
        NowPlayingHost.Content = null;
        ResetNowPlayingVisual();
        playerPage.ResetCenterVisual();
        contentHub?.Resume();
        contentHub?.SlideMediaBarIn();
        ShowPage();
    }

    // Now playing opened from the content hub collapses downward, so the back icon becomes a chevron.
    private void UpdateBackIcon()
    {
        var showChevron = nowPlayingFromHub;
        BackAnimatedIcon.Visibility = showChevron ? Visibility.Collapsed : Visibility.Visible;
        CollapseNowPlayingAnimatedIcon.Visibility = showChevron ? Visibility.Visible : Visibility.Collapsed;
    }

    private AnimatedIcon ActiveBackIcon => nowPlayingFromHub ? CollapseNowPlayingAnimatedIcon : BackAnimatedIcon;

    private void AnimateNowPlayingOpen()
    {
        nowPlayingStoryboard?.Stop();
        var slideDistance = Math.Max(140, Math.Min(WindowLayout.ActualHeight * 0.30, 240));
        NowPlayingOverlayTransform.TranslateY = slideDistance;
        NowPlayingOverlayTransform.ScaleX = 0.92;
        NowPlayingOverlayTransform.ScaleY = 0.92;
        NowPlayingOverlay.Opacity = 0;
        PlayerTitleBarTransform.Y = slideDistance;
        PlayerTitleBarHost.Opacity = 0;

        var duration = new Duration(System.TimeSpan.FromMilliseconds(360));
        var ease = new Microsoft.UI.Xaml.Media.Animation.ExponentialEase { Exponent = 5, EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.TranslateY), slideDistance, 0, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.ScaleX), 0.92, 1, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlayTransform, nameof(CompositeTransform.ScaleY), 0.92, 1, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(NowPlayingOverlay, nameof(UIElement.Opacity), 0, 1, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(PlayerTitleBarTransform, nameof(TranslateTransform.Y), slideDistance, 0, duration, ease));
        storyboard.Children.Add(CreateOverlayAnimation(PlayerTitleBarHost, nameof(UIElement.Opacity), 0, 1, duration, ease));
        nowPlayingStoryboard = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (nowPlayingStoryboard != storyboard) return;
            nowPlayingStoryboard = null;
            ResetNowPlayingVisual();
            CoverHub(nowPlayingOpen);
        };
        storyboard.Play();
    }

    private void ResetNowPlayingVisual()
    {
        NowPlayingOverlay.Opacity = 1;
        NowPlayingOverlayTransform.TranslateY = 0;
        NowPlayingOverlayTransform.ScaleX = 1;
        NowPlayingOverlayTransform.ScaleY = 1;
        PlayerTitleBarHost.Opacity = 1;
        PlayerTitleBarTransform.Y = 0;
    }

    private void OnHubMaterialChanged(string _) => DispatcherQueue.TryEnqueue(() =>
        NowPlayingBackdrop.SystemBackdrop = nowPlayingOpen ? WindowBackdropService.Create() : null);

    // A pinned sidebar is always on acrylic. The window's background ends where it starts, so the two never overlap.
    private void MakeRoomForSidebar(double width)
    {
        var margin = new Thickness(0, 0, width, WindowBackground.Margin.Bottom);
        WindowBackground.Margin = margin;
        NowPlayingBackdrop.Margin = margin;
    }

    private static Microsoft.UI.Xaml.Media.Animation.DoubleAnimation CreateOverlayAnimation(
        DependencyObject target,
        string property,
        double from,
        double to,
        Duration duration,
        Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase ease)
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = ease,
            EnableDependentAnimation = true,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private void OpenShellSettings()
    {
        SetCompactOverlay(false);
        if (inShellSettingsView is null || inShellSettingsHost is null)
        {
            inShellSettingsView = new SettingsView(ViewModel, theme => WindowLayout.RequestedTheme = theme);
            // The shell title bar floats over the page host, so settings needs the same clear top area and padding as the hub.
            inShellSettingsHost = new Grid
            {
                Padding = new Thickness(32, 56, 32, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Children = { inShellSettingsView }
            };
        }
        inShellSettingsOpen = true;
        ShowPage();
    }

    private void ShowPage()
    {
        if (ViewModel.IsFullScreen && !ViewModel.HasMedia) SetFullScreen(false);
        if (ViewModel.IsCompactOverlay && !ViewModel.HasMedia) SetCompactOverlay(false);
        // The visualiser covers the background itself, and it has to be there as soon as that fades out.
        var musicAcrylic = ViewModel.HasMedia && ViewModel.Properties?.IsVideo != true;
        var black = ViewModel.IsFullScreen && !musicAcrylic;
        WindowBackground.Visibility = (!black).ToVisibility();
        WindowLayout.Background = black ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) : null;
        var hubShown = contentHubOpen && !inShellSettingsOpen;
        if (hubShown) CloseHomePage();
        object targetPage = inShellSettingsOpen && inShellSettingsHost != null ? inShellSettingsHost
            : ViewModel.HasMedia ? playerPage
            : !startupComplete || ViewModel.IsBusy ? LoadingRing
            : !PlayerSettingsStore.Instance.HasSeenWelcome ? EnsureWelcomePage()
            : hubShown || hubOpening ? LoadingRing
            : EnsureHomePage();
        // The hub replaces the page host while it is open. Its page content is left in place so it is restored on close.
        ContentHubHost.Visibility = (hubShown && !hubCovered).ToVisibility();
        RestingList.SetCovered(hubShown && !nowPlayingOpen ? null : contentHub);
        PageHost.Visibility = hubShown ? Visibility.Collapsed : Visibility.Visible;
        HandOverSidebar();
        UpdatePlayerTitleBarVisibility();
        if (homeExiting || pageAnimating)
        {
            // A page is animating out; the next page is applied when the animation completes.
        }
        else if (ReferenceEquals(PageHost.Content, homePage) && homePage != null && ReferenceEquals(targetPage, LoadingRing))
        {
            homeExiting = true;
            HoverAnimation.FadeOut(homePage, FinishHomeExit);
        }
        else if (!nowPlayingOpen && NowPlayingHost.Content is null && !ReferenceEquals(PageHost.Content, targetPage))
        {
            // While now playing is open or still sliding away, playerPage belongs to NowPlayingHost and must not be
            // parented into PageHost. This runs again once it has gone.
            SwapPage(targetPage);
        }

        PlayerTitleBar.RequestedTheme = ViewModel.HasMedia && (ViewModel.Properties?.IsVideo == true || ViewModel.IsVisualising) ? ElementTheme.Dark : ElementTheme.Default;
        var video = ViewModel.HasMedia && ViewModel.Properties?.IsVideo == true;
        PlayerTitleBar.Title = ViewModel.HasMedia ? (ViewModel.Properties?.Title ?? AppIdentity.Name) : AppIdentity.Name;
        PlayerTitleBar.Background = null;
        if (video && IsWindowActiveForTimers()) captionTimer?.Start(); else captionTimer?.Stop();
        UpdateTitleBarVisibility();
    }

    // The shell title bar and its back/open buttons belong to the player and now playing.
    // The content hub draws its own chrome, so they stay hidden over it unless now playing is covering the window.
    private bool windowVisible = true;

    private bool IsWindowActiveForTimers() =>
        windowVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void UpdateWindowActiveState(bool visible)
    {
        windowVisible = visible;
        var active = IsWindowActiveForTimers();
        playerPage.SetHostVisible(active);
        if (!active) captionTimer?.Stop();
        else if (ViewModel.HasMedia && ViewModel.Properties?.IsVideo == true) captionTimer?.Start();
    }

    private void UpdatePlayerTitleBarVisibility()
    {
        var hubShown = contentHubOpen && !inShellSettingsOpen && !nowPlayingOpen;
        PlayerTitleBar.Visibility = ViewModel.IsFullScreen || hubShown ? Visibility.Collapsed : Visibility.Visible;
        NavButtons.Visibility = ((ViewModel.HasMedia || inShellSettingsOpen) && !hubShown).ToVisibility();
        OpenMenuButton.Visibility = (ViewModel.HasMedia && !hubShown).ToVisibility();
    }

    private const double PageSlideDistance = 24;

    /// <summary>
    /// Swaps the page host content. Opening the player or settings fades in while sliding up; closing the player
    /// fades out while sliding down. Other changes use the default crossfade.
    /// </summary>
    private void SwapPage(object targetPage)
    {
        var outgoing = PageHost.Content as FrameworkElement;
        bool closingPlayer = ReferenceEquals(outgoing, playerPage) && !ReferenceEquals(targetPage, playerPage);
        bool slideUp = ReferenceEquals(targetPage, playerPage) || ReferenceEquals(targetPage, inShellSettingsView);

        if (closingPlayer && outgoing != null)
        {
            pageAnimating = true;
            AnimatePage(outgoing, 0, PageSlideDistance, 1, 0, 220, () =>
            {
                pageAnimating = false;
                ResetPageVisual(outgoing);
                // Clear the closed player so the next ShowPage swaps in the target instead of closing it again.
                PageHost.Content = null;
                ShowPage();
            });
            return;
        }

        PageHost.Content = targetPage;
        if (targetPage is FrameworkElement incoming)
            AnimatePageIn(incoming, slideUp);
    }

    private void AnimatePageIn(FrameworkElement page, bool slideUp)
    {
        var offset = slideUp ? PageSlideDistance : 0;
        if (!slideUp)
        {
            ResetPageVisual(page);
            return;
        }
        pageAnimating = true;
        AnimatePage(page, offset, 0, 0, 1, 260, () => { pageAnimating = false; ResetPageVisual(page); });
    }

    private void ResetPageVisual(FrameworkElement page)
    {
        page.Opacity = 1;
        if (page.RenderTransform is TranslateTransform t) t.Y = 0;
    }

    private Storyboard? pageStoryboard;

    private void AnimatePage(FrameworkElement page, double fromY, double toY, double fromOpacity, double toOpacity, int milliseconds, Action completed)
    {
        pageStoryboard?.Stop();
        pageStoryboard = null;

        if (page.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            page.RenderTransform = transform;
        }
        transform.Y = fromY;
        page.Opacity = fromOpacity;

        var duration = new Duration(System.TimeSpan.FromMilliseconds(milliseconds));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var y = new DoubleAnimation { From = fromY, To = toY, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(y, transform);
        Storyboard.SetTargetProperty(y, "Y");
        sb.Children.Add(y);
        var o = new DoubleAnimation { From = fromOpacity, To = toOpacity, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(o, page);
        Storyboard.SetTargetProperty(o, "Opacity");
        sb.Children.Add(o);
        sb.Completed += (_, _) =>
        {
            if (ReferenceEquals(pageStoryboard, sb)) pageStoryboard = null;
            completed();
        };
        pageStoryboard = sb;
        sb.Play();
    }

    private void FinishHomeExit()
    {
        homeExiting = false;
        if (homePage != null) homePage.Opacity = 1;
        // Show the spinner while the media loads; ShowPage then swaps in the player when it is ready.
        PageHost.Content = LoadingRing;
        ShowPage();
    }

    private void OnControlsRevealedChanged(object? sender, System.EventArgs args) => UpdateTitleBarVisibility();

    // Windows refuses a height while the title bar is its own.
    private void SetTitleBarHeight(TitleBarHeightOption height)
    {
        var titleBar = AppWindow.TitleBar;
        if (titleBar.ExtendsContentIntoTitleBar && titleBar.PreferredHeightOption != height) titleBar.PreferredHeightOption = height;
    }

    private void UpdateTitleBarVisibility()
    {
        if (ViewModel.IsCompactOverlay)
        {
            HideCompactOverlayTitleBar();
            return;
        }
        if (ViewModel.IsFullScreen || !nowPlayingOpen)
        {
            // The player can be left while its controls, and the title bar with them, are hidden.
            if (titleHidden)
            {
                PlayerTitleBarHost.Visibility = Visibility.Visible;
                PlayerTitleBarHost.IsHitTestVisible = true;
                SetTitleBarHeight(TitleBarHeightOption.Tall);
            }
            titleHidden = false;
            // In full screen there is none. Its buttons at the left come and go with the controls.
            playerPage.IsTitleBarHidden = ViewModel.IsFullScreen && ViewModel.HasMedia && !playerPage.ControlsRevealed;
            return;
        }
        var video = ViewModel.HasMedia && ViewModel.Properties?.IsVideo == true;
        var hidden = ViewModel.HasMedia && !playerPage.ControlsRevealed;
        var targetHeight = hidden ? TitleBarHeightOption.Collapsed : TitleBarHeightOption.Tall;
        SetTitleBarHeight(targetHeight);
        if (hidden)
        {
            if (!titleHidden)
            {
                PlayerTitleBarHost.IsHitTestVisible = false;
                HoverAnimation.FadeOut(PlayerTitleBarHost, () =>
                {
                    if (titleHidden) PlayerTitleBarHost.Visibility = Visibility.Collapsed;
                });
            }
        }
        else
        {
            PlayerTitleBarHost.Visibility = Visibility.Visible;
            PlayerTitleBarHost.IsHitTestVisible = true;
            if (titleHidden && ViewModel.HasMedia)
                HoverAnimation.FadeIn(PlayerTitleBarHost);
            else
                PlayerTitleBarHost.Opacity = 1;
        }
        titleHidden = hidden;
        playerPage.IsTitleBarHidden = hidden;
        ApplyCaptionColours(video, hidden);
    }

    private void ApplyCaptionColours(bool video, bool hidden)
    {
        var transparent = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        var caption = AppWindow.TitleBar;
        Windows.UI.Color? foreground = null;
        if (video)
        {
            var scale = PlayerTitleBar.XamlRoot?.RasterizationScale ?? 1;
            var light = playerPage.CaptionNeedsLightForeground(caption.RightInset / scale, PlayerTitleBar.ActualHeight);
            foreground = light ? Windows.UI.Color.FromArgb(255, 255, 255, 255) : Windows.UI.Color.FromArgb(255, 0, 0, 0);
            var titleLight = playerPage.TitleNeedsLightForeground(System.Math.Max(1, PlayerTitleBar.ActualWidth - caption.RightInset / scale), PlayerTitleBar.ActualHeight);
            PlayerTitleBar.RequestedTheme = titleLight ? ElementTheme.Dark : ElementTheme.Light;
            PlayerTitleBar.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(titleLight
                ? Windows.UI.Color.FromArgb(255, 255, 255, 255) : Windows.UI.Color.FromArgb(255, 0, 0, 0));
        }
        else if (ViewModel.IsVisualising)
        {
            foreground = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            PlayerTitleBar.ClearValue(Control.ForegroundProperty);
        }
        else
        {
            var lightApp = ActualThemeIsLight();
            foreground = lightApp ? Windows.UI.Color.FromArgb(255, 26, 26, 26) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
            PlayerTitleBar.ClearValue(Control.ForegroundProperty);
        }
        var lightIcons = foreground.Value.R > 128;
        caption.ButtonForegroundColor = hidden ? transparent : foreground;
        caption.ButtonInactiveForegroundColor = hidden ? transparent : (ViewModel.IsVisualising || video ? foreground : InactiveCaptionForeground());
        caption.ButtonBackgroundColor = transparent;
        caption.ButtonInactiveBackgroundColor = transparent;
        caption.ButtonHoverForegroundColor = hidden ? transparent : foreground;
        caption.ButtonHoverBackgroundColor = hidden
            ? transparent
            : (lightIcons ? Windows.UI.Color.FromArgb(25, 255, 255, 255) : Windows.UI.Color.FromArgb(15, 0, 0, 0));
        caption.ButtonPressedForegroundColor = hidden ? transparent : foreground;
        caption.ButtonPressedBackgroundColor = hidden
            ? transparent
            : (lightIcons ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(25, 0, 0, 0));
    }

    private Windows.UI.Color InactiveCaptionForeground()
    {
        return ActualThemeIsLight()
            ? Windows.UI.Color.FromArgb(255, 96, 96, 96)
            : Windows.UI.Color.FromArgb(255, 170, 170, 170);
    }

    private bool ActualThemeIsLight() => WindowLayout.ActualTheme == ElementTheme.Light;

    private void OnWindowActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTitleBarVisibility();
        // With nothing playing, the line above leaves the window buttons in the old theme's colour.
        if (!ViewModel.HasMedia) ApplyCaptionColours(video: false, hidden: false);
        RefreshNoticeBrushes();
        playerPage.RefreshTheme();
    }

    private void RefreshNoticeBrushes()
    {
        if (NotificationList.ItemsSource is not IEnumerable<NoticeItem> items) return;
        var brushCritical = LibraryHubController.ThemeBrush(WindowLayout.ActualTheme, "SystemFillColorCriticalBrush");
        var brushPrimary = LibraryHubController.ThemeBrush(WindowLayout.ActualTheme, "TextFillColorPrimaryBrush");
        foreach (var item in items)
            item.TitleBrush = item.IsError ? brushCritical : brushPrimary;
    }

    private void OnAppThemeChanged(ElementTheme theme) => WindowLayout.RequestedTheme = theme;

    private void OnFullScreenRequested(object? sender, System.EventArgs args) => SetFullScreen(!ViewModel.IsFullScreen);

    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen && !ViewModel.HasMedia) return;
        if (fullScreen)
        {
            // The player fills the screen, wherever the overlay came from.
            overlayFromHub = false;
            SetCompactOverlay(false);
        }
        if (fullScreen == (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)) return;
        if (fullScreen)
        {
            windowedPresenter = AppWindow.Presenter;
            PlayerTitleBar.Window = null!;
            // The title bar stays Rise's own, though none is shown. With it given back to Windows, WinUI can crash when the
            // window next changes its size.
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            if (windowedPresenter != null) AppWindow.SetPresenter(windowedPresenter);
            else AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            windowedPresenter = null;
            SetTitleBarHeight(TitleBarHeightOption.Tall);
            PlayerTitleBar.Window = this;
        }
        ViewModel.IsFullScreen = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        ShowPage();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange) PauseWhileMinimised();
        if (!args.DidPresenterChange) return;
        ViewModel.IsFullScreen = sender.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        ShowPage();
    }

    private static WindowsMediaControls? TryCreateMediaControls(IntPtr handle)
    {
        try { return new WindowsMediaControls(handle); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SMTC init failed: {ex}");
            return null;
        }
    }

    private (string Path, string? Title, string? Artist, string? Album, byte[]? AlbumArt) lastMetadata;

    private bool? lastMediaControlsPlaying;
    private bool? lastMediaControlsHasMedia;

    private void UpdateMediaControls()
    {
        if (mediaControls == null) return;
        var playing = ViewModel.IsPlaying;
        var hasMedia = ViewModel.HasMedia;
        if (lastMediaControlsPlaying != playing || lastMediaControlsHasMedia != hasMedia)
        {
            lastMediaControlsPlaying = playing;
            lastMediaControlsHasMedia = hasMedia;
            mediaControls.SetPlaybackStatus(playing, hasMedia);
        }
        var props = ViewModel.Properties;
        if (props is null) return;
        // A stream's title and cover arrive after it starts, and a radio station's change while it plays.
        var metadata = (props.Path, props.Title, props.Artist, props.Album, props.AlbumArt);
        if (metadata != lastMetadata)
        {
            lastMetadata = metadata;
            mediaControls.SetMetadata(props.Title, props.Artist, props.Album, props.AlbumArt, props.IsStream);
        }
    }

    private void OnSettingsRequested(object? sender, System.EventArgs args)
    {
        playerPage.HideMenus();
        if (HubOwnsSidebar) contentHub?.ToggleSidebar(HubPlayerAction.Settings);
        else playerPage.OpenSettingsSidebar();
    }

    private void OnLyricsSettingsRequested(object? sender, System.EventArgs args)
    {
        if (HubOwnsSidebar) contentHub?.ShowLyricsSettings();
        else playerPage.OpenLyricsSettings();
    }

    // The queue, lyrics and settings slide in over whichever of the two is on screen.
    private bool HubOwnsSidebar => contentHub is not null && contentHubOpen && !inShellSettingsOpen && !nowPlayingOpen;

    // The one giving the sidebar up goes first, because there is a single lyrics view to pass between them.
    private void HandOverSidebar()
    {
        if (HubOwnsSidebar)
        {
            playerPage.SetOnScreen(false);
            contentHub?.SetOwnsSidebar(true);
        }
        else
        {
            contentHub?.SetOwnsSidebar(false);
            playerPage.SetOnScreen(true);
        }
    }

    private void OnStreamRequested(object? sender, System.EventArgs args) => _ = ErrorDialog.Guard(WindowLayout.XamlRoot, OpenStreamDialogAsync);

    private async Task OpenStreamDialogAsync()
    {
        if (streamDialogOpen) return;
        streamDialogOpen = true;
        var dialog = EnsureStreamDialog();
        dialog.XamlRoot = WindowLayout.XamlRoot;
        playerPage.HideMenus();
        try { await dialog.ShowInAppThemeAsync(); }
        catch (InvalidOperationException) { ViewModel.Error = Strings.Get("Ui_Stream_Failed.Text"); }
        finally { streamDialogOpen = false; }
    }

    private async void OnStreamPlayClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            await ErrorDialog.Guard(WindowLayout.XamlRoot, () => ViewModel.OpenStreamCommand.ExecuteAsync(null));
            args.Cancel = ViewModel.StreamError.Length > 0;
        }
        finally { deferral.Complete(); }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (nowPlayingOpen && playerPage.HandleDiscMenuKey(args.Key, ContentHubHost))
        {
            args.Handled = true;
            return;
        }
        // Space goes to the shortcut it has rather than to the button that has the focus.
        if (args.Key == Windows.System.VirtualKey.Space && nowPlayingOpen && ViewModel.HasMedia)
        {
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(WindowLayout.XamlRoot);
            if (focused is not TextBox and not RichEditBox and not PasswordBox and not AutoSuggestBox)
            {
                playerPage.HandleKeyDown(args);
            }
        }
    }

    // Files dropped anywhere play, except where a page has its own use for them: the queue adds them, and the library adds
    // folders. Such a page has marked it as taken, and says itself what it does. It must not handle the event: then nothing
    // comes here, and the prompt would stay over it.
    private void OnFilesDragOver(object sender, DragEventArgs args)
    {
        filesDragLeft.Stop();
        var isTaken = DropPrompt.IsTaken;
        DropPrompt.IsTaken = false;
        if (isTaken || !ViewModel.CanOpenSource || !args.DataView.Contains(StandardDataFormats.StorageItems))
        {
            FilesDropPrompt.Hide();
            return;
        }
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.IsCaptionVisible = false;
        args.DragUIOverride.IsGlyphVisible = false;
        FilesDropPrompt.Show(Strings.Get("Shell_DropFiles_Title"), Strings.Get("Shell_DropFiles_Message"));
    }

    // Also comes when the pointer only goes from one thing in the window to the next.
    private void OnFilesDragLeave(object sender, DragEventArgs args) => filesDragLeft.Start();

    private void OnFilesDrop(object sender, DragEventArgs args)
    {
        FilesDropPrompt.Hide();
        if (args.Handled || !ViewModel.CanOpenSource || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.Handled = true;
        var data = args.DataView;
        ViewModel.Run(async () =>
        {
            var paths = (await data.GetStorageItemsAsync()).Select(item => item.Path).ToArray();
            var files = await DroppedFiles.ToPlayAsync(paths);
            if (files.Length == 0) files = await DroppedFiles.ToQueueAsync(paths);
            if (files.Length > 0) await ViewModel.OpenAsync(files);
        });
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == Windows.System.VirtualKey.Escape)
        {
            if (ViewModel.IsCompactOverlay)
            {
                SetCompactOverlay(false, animate: true);
                args.Handled = true;
                return;
            }
            if (ViewModel.IsFullScreen)
            {
                SetFullScreen(false);
                args.Handled = true;
                return;
            }
            if (nowPlayingOpen)
            {
                HideNowPlaying();
                args.Handled = true;
                return;
            }
        }
        if (Rise.App.Player.Extensions.FeedbackShortcut.TryHandle(args)) return;
        playerPage.HandleKeyDown(args);
    }

    private void OnBackPointerEntered(object sender, PointerRoutedEventArgs args) => AnimatedIcon.SetState(ActiveBackIcon, "PointerOver");
    private void OnBackPointerExited(object sender, PointerRoutedEventArgs args) => AnimatedIcon.SetState(ActiveBackIcon, "Normal");
    private void OnBackPointerPressed(object sender, PointerRoutedEventArgs args) => AnimatedIcon.SetState(ActiveBackIcon, "Pressed");
    private void OnBackPointerReleased(object sender, PointerRoutedEventArgs args) => AnimatedIcon.SetState(ActiveBackIcon, "PointerOver");

    private bool launchResizeAvailable = true;

    private void OnVideoSizeReady(object? sender, VideoSize size)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var when = PlayerSettingsStore.Instance.AutoResize;
            var isFirst = launchResizeAvailable;
            if (when == "launch") launchResizeAvailable = false;
            if (ViewModel.IsFullScreen || AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
                return;

            var chromeHeight = AppWindow.Size.Height - AppWindow.ClientSize.Height;
            var chromeWidth = AppWindow.Size.Width - AppWindow.ClientSize.Width;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            if (WindowRules.SizeForVideo(when, isFirst, new(size.Width, size.Height),
                new(work.Width, work.Height), new(chromeWidth, chromeHeight)) is { } fit)
                AppWindow.Resize(new Windows.Graphics.SizeInt32(fit.Width, fit.Height));
        });
    }

    // Closing stops a device's firmware update, so the window stays open while the user is asked.
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (isLeaving) return;
        var leaving = ContentHubView.ConfirmLeaveDeviceAsync();
        ViewModel.Run(async () =>
        {
            if (!await leaving || isLeaving) return;
            isLeaving = true;
            try { await LetGoOfPicturesAsync(); }
            finally { Close(); }
        });
    }

    private bool isLeaving;

    // What the lyrics draw with is given back by the garbage collector. Once the window is gone so is the compositor, and
    // giving something back to it then ends the app as a crash. So it is done while the window is only hidden.
    private async Task LetGoOfPicturesAsync()
    {
        // WinUI lets go of a visual when it next draws, which it does not do for a hidden window.
        var frames = TimeSpan.FromMilliseconds(50);
        playerPage.CloseSidebar();
        contentHub?.SetOwnsSidebar(false);
        await Task.Delay(frames);
        AppWindow.Hide();
        await Task.WhenAny(Task.Run(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }), Task.Delay(TimeSpan.FromSeconds(1)));
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        PlayerSettingsStore.Instance.Changed -= OnSettingChanged;
        DialogTheme.Showing -= LeaveCompactOverlay;
        // A maximised window keeps the size it had before, and so does one that is a compact overlay.
        if (ViewModel.IsCompactOverlay)
        {
            KeepOverlayPlace();
            PlayerSettingsStore.Instance.SaveWindowSize(fullPlace.Width, fullPlace.Height);
        }
        else if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            PlayerSettingsStore.Instance.SaveWindowSize(SettledPlace.Width, SettledPlace.Height);
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnWindowMoving;
        EndMorph();
        ViewModel.PropertyChanged -= OnPlayerChanged;
        mediaControls?.Dispose();
        playerPage.ControlsRevealedChanged -= OnControlsRevealedChanged;
        ViewModel.FullScreenRequested -= OnFullScreenRequested;
        ViewModel.CompactOverlayRequested -= OnCompactOverlayRequested;
        ViewModel.StreamRequested -= OnStreamRequested;
        ViewModel.AudioCdOpening -= OnAudioCdOpening;
        ViewModel.AudioCdOpened -= OnAudioCdOpened;
        ViewModel.AudioCdUnavailable -= OnAudioCdUnavailable;
        ViewModel.SettingsRequested -= OnSettingsRequested;
        ViewModel.LyricsSettingsRequested -= OnLyricsSettingsRequested;
        StreamingLibraryStore.StatusChanged -= OnStreamingLibraryStatusChanged;
        ViewModel.VideoSizeReady -= OnVideoSizeReady;
        StreamDialog?.Hide();
        AppWindow.Changed -= OnAppWindowChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        captionTimer.Stop();
        contentHub?.Shutdown();
        PlayerSettingsStore.Instance.HubMaterialChanged -= OnHubMaterialChanged;
        playerPage.Dispose();
        ViewModel.Dispose();
    }
}
