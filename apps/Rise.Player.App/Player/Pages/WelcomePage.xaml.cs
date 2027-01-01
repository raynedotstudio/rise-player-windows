using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using System;
using System.ComponentModel;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// First-run setup, one subject to a page. Everything has a working default, so any page can be passed by.
public sealed partial class WelcomePage : UserControl
{
    private const double SlideDistance = 48;

    private int shownStep;
    private Storyboard? slide;
    private bool hasGreeted;
    private InputActivationListener? activation;

    internal WelcomePage(PlayerViewModel player)
    {
        var dispatcher = new UiDispatcher(DispatcherQueue);
        ViewModel = new OnboardingViewModel(player, dispatcher);
        Settings = new SettingsViewModel(player, PlayerSettingsStore.Instance);
        Streaming = new StreamingServicesSettingsViewModel(new StreamingAuthService(() => XamlRoot), dispatcher);
        InitializeComponent();
        new Controls.ScrollEdge(ScrolledAway, Controls.ScrollEdgePlace.Open).Follow(Root);
        var customAccent = Strings.Get("Settings_CustomAccentColour.Header");
        ToolTipService.SetToolTip(CustomAccentButton, customAccent);
        AutomationProperties.SetName(CustomAccentButton, customAccent);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Finished += OnFinished;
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

    internal static Visibility StatusVisibility(bool isSignedIn) => isSignedIn.ToVisibility();

    internal static string ServiceActionName(string action, string service) => $"{action}, {service}";

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Coming back from Windows Settings, the default apps may have changed.
        activation = InputActivationListener.GetForWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        activation.InputActivationChanged += OnActivationChanged;
        if (ViewModel.StepIndex != 0) return;
        if (hasGreeted || !Motion.IsOn) StartButton.Focus(FocusState.Programmatic);
        else PlayIntro();
    }

    private static string Welcome { get; } = Strings.Format("Welcome_Title", AppIdentity.Name);

    private void PlayIntro()
    {
        var intro = new WelcomeIntro(GreetingLogo);
        AutomationProperties.SetName(intro, Welcome);
        Grid.SetRowSpan(intro, 2);
        // Nothing on the page can be reached before it is seen.
        Greeting.Opacity = 0;
        StepScroll.IsEnabled = false;
        intro.Settling += (_, _) =>
        {
            var entrance = GreetingEntrance();
            GreetingLogo.Opacity = 0;
            Greeting.Opacity = 1;
            StepScroll.IsEnabled = true;
            entrance.Begin();
        };
        intro.Finished += (_, _) =>
        {
            hasGreeted = !intro.WasTakenAway;
            Greeting.Opacity = 1;
            GreetingLogo.Opacity = 1;
            if (intro.WasTakenAway) Root.Children.Remove(intro);
            else FadeAway(intro);
            StepScroll.IsEnabled = true;
            // Without the outline, which would jump in as everything comes to rest.
            if (IsLoaded) StartButton.Focus(FocusState.Pointer);
        };
        Root.Children.Add(intro);
    }

    // The logo it puts together is that of a release. An experimental or preview version has its own, which shows through as this goes.
    private void FadeAway(WelcomeIntro intro)
    {
        intro.IsHitTestVisible = false;
        var fade = new Storyboard();
        AddTo(fade, intro, "Opacity", 1, 0, 300);
        fade.Completed += (_, _) => Root.Children.Remove(intro);
        fade.Begin();
    }

    // What is under the logo rises into place, one after another.
    private Storyboard GreetingEntrance()
    {
        var entrance = new Storyboard();
        for (var i = 1; i < Greeting.Children.Count; i++)
        {
            var offset = new TranslateTransform();
            var part = Greeting.Children[i];
            part.RenderTransform = offset;
            var wait = 150 + i * 90;
            AddTo(entrance, offset, "Y", 24, 0, 420, wait);
            AddTo(entrance, part, "Opacity", 0, 1, 420, wait);
        }
        return entrance;
    }

    private static void AddTo(Storyboard storyboard, DependencyObject target, string property, double from, double to, double milliseconds, double wait = 0)
    {
        // Key frames also hold the first value during the wait.
        var animation = new DoubleAnimationUsingKeyFrames();
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(wait), Value = from });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(wait + milliseconds),
            Value = to,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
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
        if (!Motion.IsOn) return;
        slide = new Storyboard();
        AddTo(slide, StepOffset, "X", from, 0, 260);
        AddTo(slide, StepHost, "Opacity", 0, 1, 260);
        slide.Play();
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

    private void OnFinished(object? sender, EventArgs e)
    {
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
