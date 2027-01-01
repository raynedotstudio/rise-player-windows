using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

public sealed partial class StreamingLoginDialog : ContentDialog
{
    private readonly StreamingProvider provider;
    private readonly DispatcherQueueTimer pollTimer;
    private StreamingSignInPage? page;
    private StreamingSession? sessionFound;
    private bool isLooking;
    private bool isClosed;
    // The page being left still has the old account, so nothing is read until the next one has loaded.
    private bool isLeavingPage;
    private bool isErrorPage;
    // The second half of signing in to Spotify.
    private SpotifySetup? setup;

    internal StreamingSession? ResultSession { get; private set; }

    public StreamingSignInViewModel ViewModel { get; }

    internal StreamingLoginDialog(StreamingProvider provider)
    {
        this.provider = provider;
        ViewModel = new StreamingSignInViewModel(provider);
        InitializeComponent();
        AutomationProperties.SetName(this, ViewModel.Title);
        Logo.Source = ServiceIcons.LogoSource(StreamingLogos.For(provider));
        var close = Strings.Get("Common_Close");
        AutomationProperties.SetName(CloseButton, close);
        ToolTipService.SetToolTip(CloseButton, close);

        pollTimer = DispatcherQueue.CreateTimer();
        pollTimer.Interval = TimeSpan.FromMilliseconds(1000);
        pollTimer.OnTick(this, static async dialog => await dialog.LookAsync());

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        FitToWindow();
        XamlRoot.Changed += OnWindowChanged;
        await StartAsync();
    }

    private void Show(StreamingSignInStage stage, string text = "")
    {
        ViewModel.Show(stage, text);
        var isPage = stage == StreamingSignInStage.Page;
        Browser.Opacity = isPage ? 1 : 0;
        Browser.IsHitTestVisible = isPage;
        Browser.IsTabStop = isPage;
    }

    private async Task StartAsync()
    {
        Show(StreamingSignInStage.Connecting);
        try
        {
            // The browser keeps who is signed in for the service's player, which plays from the same folder.
            await Browser.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
            if (isClosed) return;
            var core = Browser.CoreWebView2;
            core.Profile.PreferredColorScheme = ActualTheme == ElementTheme.Light ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;

            page = StreamingShell.Client.BeginSignIn(provider);
            if (page.Script.Length > 0) await core.AddScriptToExecuteOnDocumentCreatedAsync(page.Script);
            core.ContentLoading += OnContentLoading;
            core.DOMContentLoaded += OnDomContentLoaded;
            OpenLoginPage();
        }
        catch (Exception ex)
        {
            Show(StreamingSignInStage.Failed, ex.Message);
        }
    }

    // The same size at every stage, so the dialog does not jump.
    private void FitToWindow()
    {
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 96, 288, 560);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 96, 320, 680);
    }

    private void OnWindowChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        switch (ViewModel.Stage)
        {
            case StreamingSignInStage.AlreadySignedIn:
                Finish(sessionFound!);
                break;
            case StreamingSignInStage.NeedsPremium:
                await UseOtherAccountAsync();
                break;
            case StreamingSignInStage.Failed when page is not null:
                OpenLoginPage();
                break;
            case StreamingSignInStage.Failed:
                await StartAsync();
                break;
        }
    }

    private async void OnOtherAccountClick(object sender, RoutedEventArgs e) => await UseOtherAccountAsync();

    private void OpenLoginPage()
    {
        isLeavingPage = true;
        Show(StreamingSignInStage.Connecting);
        pollTimer.Stop();
        Browser.CoreWebView2.Navigate(page!.Url);
    }

    // Nobody is signed in to Spotify until its player is set up too.
    private void Finish(StreamingSession session)
    {
        pollTimer.Stop();
        if (provider != StreamingProvider.Spotify || StreamingShell.Client.SoloistStatus == SoloistStatus.Unsupported)
        {
            ResultSession = session;
            Hide();
            return;
        }
        if (setup is not null) return;
        // Left open, its page would show up in Spotify as another device to play on.
        CloseBrowser();
        SignInContent.Visibility = Visibility.Collapsed;
        setup = new SpotifySetup();
        setup.Done += () =>
        {
            ResultSession = session;
            Hide();
        };
        setup.Cancelled += Hide;
        Card.Children.Add(setup);
    }

    private void CloseBrowser()
    {
        if (Browser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.NavigationCompleted -= OnNavigationCompleted;
            core.ContentLoading -= OnContentLoading;
            core.DOMContentLoaded -= OnDomContentLoaded;
        }
        Browser.Close();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        isClosed = true;
        pollTimer.Stop();
        XamlRoot.Changed -= OnWindowChanged;
        if (setup is null)
        {
            CloseBrowser();
            return;
        }
        setup.Stop();
        // Half a setup is of no use.
        if (ResultSession is null) StreamingShell.Client.ForgetSoloist();
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        ViewModel.ShowPageLoading(true);
    }

    // The old page is gone from here on, and with it the old account.
    private void OnContentLoading(CoreWebView2 sender, CoreWebView2ContentLoadingEventArgs args)
    {
        isErrorPage = args.IsErrorPage;
        if (!isLeavingPage) return;
        isLeavingPage = false;
        sessionFound = null;
        StreamingShell.Client.LeaveSignInPage();
    }

    // The page can be used from here. Its pictures and scripts can take several seconds more.
    private async void OnDomContentLoaded(CoreWebView2 sender, CoreWebView2DOMContentLoadedEventArgs args)
    {
        if (isErrorPage) return;
        pollTimer.Start();
        await LookAsync();
    }

    private async void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        ViewModel.ShowPageLoading(false);
        // A redirect cancels the navigation it replaces.
        if (args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        // An error the service answered with is a page of its own, which may be one to act on.
        if (!args.IsSuccess && args.HttpStatusCode == 0)
        {
            pollTimer.Stop();
            Show(StreamingSignInStage.Failed, Strings.Get("StreamingSignIn_CheckConnection"));
            return;
        }
        pollTimer.Start();
        await LookAsync();
    }

    // Hands what the page has to the shared core, which says what to do next.
    private async Task LookAsync()
    {
        if (isLooking || isLeavingPage || isClosed || setup is not null || ViewModel.HasActions || Browser.CoreWebView2 is not { } core) return;
        isLooking = true;
        try
        {
            var step = await StreamingShell.Client.LookAtSignInAsync(provider, new(core.Source, await FoundAsync(core), await CookiesAsync(core)));
            // The page may have been left, or the dialog closed, while it was being read.
            if (!isLeavingPage && !isClosed && !ViewModel.HasActions) Follow(step);
        }
        catch (Exception)
        {
            // The page can be on its way elsewhere while the user signs in. The next look comes in a second.
        }
        finally
        {
            isLooking = false;
        }
    }

    private void Follow(StreamingSignInStep step)
    {
        switch (step.Stage)
        {
            case StreamingSignInStep.StageName.Page:
                Show(StreamingSignInStage.Page);
                break;
            case StreamingSignInStep.StageName.Checking:
                Show(StreamingSignInStage.Checking);
                break;
            case StreamingSignInStep.StageName.PlanUnknown:
                Show(StreamingSignInStage.Checking, Strings.Get("StreamingSignIn_PlanRetry"));
                break;
            case StreamingSignInStep.StageName.NeedsPremium:
                pollTimer.Stop();
                Show(StreamingSignInStage.NeedsPremium, Strings.Get("StreamingSignIn_NeedsPremiumText"));
                break;
            case StreamingSignInStep.StageName.AlreadySignedIn:
                pollTimer.Stop();
                sessionFound = step.Session;
                Show(StreamingSignInStage.AlreadySignedIn);
                break;
            case StreamingSignInStep.StageName.SignedIn:
                Finish(step.Session!);
                break;
        }
    }

    // A script's answer comes as JSON.
    private async Task<string?> FoundAsync(CoreWebView2 core) =>
        JsonSerializer.Deserialize(await core.ExecuteScriptAsync(page!.Probe), AppJsonContext.Default.String);

    private async Task<Dictionary<string, string>> CookiesAsync(CoreWebView2 core)
    {
        var cookies = new Dictionary<string, string>();
        foreach (var cookie in await core.CookieManager.GetCookiesAsync(page!.CookiesOf)) cookies[cookie.Name] = cookie.Value;
        return cookies;
    }

    // Signs the service's page out, so that it asks who to sign in.
    private async Task UseOtherAccountAsync()
    {
        isLeavingPage = true;
        Show(StreamingSignInStage.Connecting);
        try
        {
            var core = Browser.CoreWebView2;
            foreach (var site in page!.Sites)
            {
                foreach (var cookie in await core.CookieManager.GetCookiesAsync(site)) core.CookieManager.DeleteCookie(cookie);
                await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", $$"""{"origin":"{{site}}","storageTypes":"all"}""");
            }
            if (!isClosed) OpenLoginPage();
        }
        catch (Exception ex)
        {
            isLeavingPage = false;
            if (!isClosed) Show(StreamingSignInStage.Failed, ex.Message);
        }
    }
}
