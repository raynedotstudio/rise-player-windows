using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using System;
using System.ComponentModel;

namespace Rise.App.Player;

// First-run setup, one subject to a page. Everything has a working default, so any page can be passed by.
public sealed partial class WelcomePage : UserControl
{
    private const double SlideDistance = 48;

    private int shownStep;
    private Storyboard? slide;
    private InputActivationListener? activation;

    internal WelcomePage(PlayerViewModel player)
    {
        var dispatcher = new UiDispatcher(DispatcherQueue);
        ViewModel = new OnboardingViewModel(player, dispatcher);
        Settings = new SettingsViewModel(player, PlayerSettingsStore.Instance);
        Streaming = new StreamingServicesSettingsViewModel(new StreamingAuthService(() => XamlRoot), dispatcher);
        InitializeComponent();
        var customAccent = Strings.Get("Settings_CustomAccentColour.Header");
        ToolTipService.SetToolTip(CustomAccentButton, customAccent);
        AutomationProperties.SetName(CustomAccentButton, customAccent);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Finished += OnFinished;
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // Raised once, when setup is finished or skipped.
    internal event EventHandler? Finished;

    internal OnboardingViewModel ViewModel { get; }

    internal SettingsViewModel Settings { get; }

    internal StreamingServicesSettingsViewModel Streaming { get; }

    internal LyricsSettingsViewModel Lyrics { get; } = new();

    internal string BackgroundHeader { get; } = Strings.Get("Settings_WindowBackground.Header");

    internal static Visibility OnStep(int current, int step) => (current == step).ToVisibility();

    internal static Visibility PastStart(int current) => (current > 0).ToVisibility();

    internal static Visibility EitherVisible(bool first, bool second) => (first || second).ToVisibility();

    internal static Visibility StatusVisibility(bool isSignedIn, string? blockedBy) => (isSignedIn || blockedBy is not null).ToVisibility();

    internal static string ServiceActionName(string action, string service) => $"{action}, {service}";

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Coming back from Windows Settings, the default apps may have changed.
        activation = InputActivationListener.GetForWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        activation.InputActivationChanged += OnActivationChanged;
        if (ViewModel.StepIndex == 0) StartButton.Focus(FocusState.Programmatic);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (activation is not null) activation.InputActivationChanged -= OnActivationChanged;
        activation = null;
    }

    private void OnActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args)
    {
        if (ViewModel.StepIndex == OnboardingViewModel.DefaultPlayerStep) ShowDefaultApps();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(OnboardingViewModel.StepIndex)) return;
        var from = shownStep;
        shownStep = ViewModel.StepIndex;
        if (shownStep == OnboardingViewModel.OnlineStep) _ = LoadLyricsAsync();
        if (shownStep == OnboardingViewModel.DefaultPlayerStep) ShowDefaultApps();
        StepScroll.ChangeView(null, 0, null, disableAnimation: true);
        // The button that was pressed is gone when setup leaves or returns to its first page.
        if (from == 0) DispatcherQueue.TryEnqueue(() => NextButton.Focus(FocusState.Programmatic));
        else if (shownStep == 0) DispatcherQueue.TryEnqueue(() => StartButton.Focus(FocusState.Programmatic));
        Slide(shownStep > from ? SlideDistance : -SlideDistance);
    }

    // The new page comes in from the side being moved towards.
    private void Slide(double from)
    {
        slide?.Stop();
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        slide = new Storyboard();
        Add(StepOffset, "X", from, 0);
        Add(StepHost, "Opacity", 0, 1);
        slide.Begin();

        void Add(DependencyObject target, string property, double start, double end)
        {
            var animation = new DoubleAnimation
            {
                From = start,
                To = end,
                Duration = TimeSpan.FromMilliseconds(260),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            slide!.Children.Add(animation);
        }
    }

    private async System.Threading.Tasks.Task LoadLyricsAsync()
    {
        await ErrorDialog.Guard(XamlRoot, Lyrics.LoadAsync);
        LyricsCard.Visibility = Lyrics.IsExtensionLoaded.ToVisibility();
    }

    private void ShowDefaultApps()
    {
        MusicAppText.Text = WindowsMediaPropertyStorage.DefaultAppName(".mp3");
        VideoAppText.Text = WindowsMediaPropertyStorage.DefaultAppName(".mp4");
    }

    // Someone who signs in during setup most likely wants their library here, and the switch for it appears as it turns on.
    private void OnSessionChanged(object? sender, StreamingProvider provider) =>
        DispatcherQueue.TryEnqueue(() => Settings.FusedLibrary = StreamingSessionStore.SignedInProvider is not null);

    private void OnFinished(object? sender, EventArgs e)
    {
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        Streaming.Unsubscribe();
        Finished?.Invoke(this, EventArgs.Empty);
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LibraryFolderItem folder })
            ViewModel.RemoveFolderCommand.Execute(folder);
    }

    private void OnOpenDefaultAppsClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, SettingsGeneralPage.OpenDefaultAppsAsync);
}
