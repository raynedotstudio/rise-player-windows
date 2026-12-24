using System;
using System.Linq;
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

namespace Rise.App.Player;

public sealed partial class StreamingLoginDialog : ContentDialog
{
    private const string SpotifyLoginUrl = "https://accounts.spotify.com/en/login?continue=https%3A%2F%2Fopen.spotify.com%2F";

    private readonly StreamingProvider provider;
    private readonly DispatcherQueueTimer pollTimer;
    private string? capturedSpotifyBearer;
    private string? capturedSpotifyClientToken;
    private bool probingSession;
    private bool isStarted;
    private bool isClosed;
    // Spotify in Rise needs Premium. The plan is read from what the page itself loads; only if the page has not said
    // within a few seconds is Spotify asked (see StreamingClient.SpotifyPlanAsync), and then no sooner than nextPlanCheck. A free
    // account's token is refused.
    private static readonly TimeSpan PlanFromPageWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PlanRetryInterval = TimeSpan.FromSeconds(15);
    private string spotifyProduct = "";
    private DateTimeOffset? planWaitStarted;
    private string? refusedSpotifyToken;
    private DateTimeOffset nextPlanCheck;
    // How long a page that looks signed in may stay unseen without giving a session, before the user gets to see why.
    private static readonly TimeSpan UnseenPageWait = TimeSpan.FromSeconds(15);
    private DateTimeOffset? unseenSince;
    // The page being left still has the old account, so nothing is read until the next one has loaded.
    private bool isLeavingPage;
    private bool isErrorPage;
    // The user has seen the page, so a session it gives is one they just signed in to.
    private bool hasShownPage;
    private StreamingSession? sessionFound;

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
        pollTimer.Tick += async (_, _) => await TryCaptureSessionAsync();

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        FitToWindow();
        XamlRoot.Changed += OnWindowChanged;
        await StartAsync();
    }

    private string LoginUrl => provider == StreamingProvider.AppleMusic
        // Opens Apple's sign-in sheet straight away; any other page of the web player opens signed out.
        ? "https://music.apple.com/login"
        : SpotifyLoginUrl;

    private void Show(StreamingSignInStage stage, string text = "")
    {
        ViewModel.Show(stage, text);
        var isPage = stage == StreamingSignInStage.Page;
        hasShownPage |= isPage;
        Browser.Opacity = isPage ? 1 : 0;
        Browser.IsHitTestVisible = isPage;
        Browser.IsTabStop = isPage;
    }

    private async Task StartAsync()
    {
        Show(StreamingSignInStage.Connecting);
        try
        {
            // The shared profile is the one the Apple Music player plays with, so signing in here enables full songs.
            await Browser.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
            if (isClosed) return;
            var core = Browser.CoreWebView2;
            core.Profile.PreferredColorScheme = ActualTheme == ElementTheme.Light ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;

            if (provider == StreamingProvider.Spotify)
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                    (() => {
                        if (window.__riseFetchHooked) return;
                        window.__riseFetchHooked = true;
                        window.__riseSpotifyAuth = { bearer: '', clientToken: '', product: '' };
                        // The page loads the account's plan for itself; it is read from those responses.
                        const readProduct = (url, data) => {
                            if (!data || typeof data !== 'object') return '';
                            const account = data.data && data.data.me && data.data.me.account;
                            if (account && typeof account.product === 'string') return account.product;
                            if (url.includes('product_state') && typeof data.type === 'string') return data.type;
                            if (/\/v1\/me(\?|$)/.test(url) && typeof data.product === 'string') return data.product;
                            return '';
                        };
                        const noteProduct = (url, response) => {
                            if (!/pathfinder|product_state|\/v1\/me(\?|$)/.test(url) || !response.ok) return;
                            response.clone().json().then((data) => {
                                const product = readProduct(url, data);
                                if (product) window.__riseSpotifyAuth.product = product;
                            }).catch(() => {});
                        };
                        const origFetch = window.fetch;
                        window.fetch = function(input, init) {
                            const url = typeof input === 'string' ? input : (input && input.url) || '';
                            try {
                                const h = (init && init.headers) || (input && input.headers);
                                const readHeader = (name) => {
                                    if (!h) return '';
                                    if (typeof h.get === 'function') return h.get(name) || h.get(name.toLowerCase()) || '';
                                    return h[name] || h[name.toLowerCase()] || '';
                                };
                                const auth = readHeader('Authorization');
                                if (auth && auth.toLowerCase().startsWith('bearer ')) {
                                    window.__riseSpotifyAuth.bearer = auth.slice(7).trim();
                                }
                                const ct = readHeader('client-token');
                                if (ct) {
                                    window.__riseSpotifyAuth.clientToken = ct.trim();
                                }
                            } catch {}
                            const result = origFetch.apply(this, arguments);
                            result.then((response) => noteProduct(url, response)).catch(() => {});
                            return result;
                        };
                    })();
                    """);

                core.AddWebResourceRequestedFilter("https://api.spotify.com/*", CoreWebView2WebResourceContext.All);
                core.AddWebResourceRequestedFilter("https://api-partner.spotify.com/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnSpotifyWebResourceRequested;
            }

            core.ContentLoading += OnContentLoading;
            core.DOMContentLoaded += OnDomContentLoaded;
            isStarted = true;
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
            case StreamingSignInStage.Failed when isStarted:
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
        hasShownPage = false;
        unseenSince = null;
        Show(StreamingSignInStage.Connecting);
        pollTimer.Stop();
        Browser.CoreWebView2.Navigate(LoginUrl);
    }

    private void Finish(StreamingSession session)
    {
        ResultSession = session;
        pollTimer.Stop();
        Hide();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        isClosed = true;
        pollTimer.Stop();
        XamlRoot.Changed -= OnWindowChanged;
        if (Browser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.NavigationCompleted -= OnNavigationCompleted;
            core.ContentLoading -= OnContentLoading;
            core.DOMContentLoaded -= OnDomContentLoaded;
            core.WebResourceRequested -= OnSpotifyWebResourceRequested;
        }
    }

    private void OnSpotifyWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (args.Request.Headers.Contains("client-token"))
        {
            var clientToken = args.Request.Headers.GetHeader("client-token");
            if (!string.IsNullOrWhiteSpace(clientToken))
                capturedSpotifyClientToken = clientToken.Trim();
        }
        if (!args.Request.Headers.Contains("Authorization")) return;
        var auth = args.Request.Headers.GetHeader("Authorization");
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = auth["Bearer ".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(token))
                capturedSpotifyBearer = token;
        }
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
        ForgetCapturedTokens();
    }

    // The page can be used from here. Its pictures and scripts can take several seconds more.
    private async void OnDomContentLoaded(CoreWebView2 sender, CoreWebView2DOMContentLoadedEventArgs args)
    {
        if (isErrorPage) return;
        pollTimer.Start();
        await TryCaptureSessionAsync();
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
        await TryCaptureSessionAsync();
    }

    private async Task TryCaptureSessionAsync()
    {
        if (probingSession || isLeavingPage || ResultSession is not null || Browser.CoreWebView2 is null || ViewModel.HasActions)
            return;

        probingSession = true;
        try
        {
            var currentUri = Browser.Source;
            if (currentUri is null) return;

            var captured = provider == StreamingProvider.Spotify
                ? await TryCaptureSpotifyAsync(currentUri)
                : await TryCaptureAppleMusicAsync(currentUri);
            // The page may have been left, or the dialog closed, while it was being read.
            if (isLeavingPage || isClosed || ViewModel.HasActions) return;
            if (captured is null)
            {
                await ShowPageWhenNeededAsync(currentUri);
                return;
            }
            if (provider == StreamingProvider.Spotify && !await AcceptSpotifyPlanAsync(captured)) return;
            if (isLeavingPage || isClosed) return;

            if (hasShownPage)
            {
                Finish(captured);
                return;
            }
            // Signing out of Rise leaves the page signed in, so ask before using that account again.
            pollTimer.Stop();
            sessionFound = captured;
            Show(StreamingSignInStage.AlreadySignedIn);
        }
        catch (Exception)
        {
            // Ignore transient script/navigation errors while user is signing in.
        }
        finally
        {
            probingSession = false;
        }
    }

    // The page stays unseen while it looks signed in, as it only needs a moment to give the session.
    private async Task ShowPageWhenNeededAsync(Uri currentUri)
    {
        if (provider == StreamingProvider.AppleMusic && ViewModel.Stage == StreamingSignInStage.Page) return;
        var isSignedIn = provider == StreamingProvider.Spotify
            ? currentUri.Host.Equals("open.spotify.com", StringComparison.OrdinalIgnoreCase)
            : (await Browser.CoreWebView2.CookieManager.GetCookiesAsync("https://music.apple.com")).Any(cookie => cookie.Name == "media-user-token");
        if (!isSignedIn)
        {
            unseenSince = null;
            Show(StreamingSignInStage.Page);
            return;
        }
        unseenSince ??= DateTimeOffset.UtcNow;
        Show(DateTimeOffset.UtcNow - unseenSince < UnseenPageWait ? StreamingSignInStage.Checking : StreamingSignInStage.Page);
    }

    private async Task<StreamingSession?> TryCaptureSpotifyAsync(Uri currentUri)
    {
        if (!currentUri.Host.Contains("open.spotify.com", StringComparison.OrdinalIgnoreCase))
            return null;

        var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync("https://open.spotify.com");
        var hasUserCookie = cookies.Any(c => string.Equals(c.Name, "sp_dc", StringComparison.Ordinal));
        if (!hasUserCookie)
            return null;

        // Also read any token captured by our injected fetch hook or embedded session JSON.
        const string probeScript = """
            (() => {
                try {
                    const hooked = window.__riseSpotifyAuth;
                    const product = (hooked && hooked.product) || '';
                    if (hooked && hooked.bearer) {
                        return JSON.stringify({ token: hooked.bearer, clientToken: hooked.clientToken || '', expires: 0, product });
                    }
                    const el = document.getElementById('session');
                    if (el && el.textContent) {
                        const data = JSON.parse(el.textContent);
                        if (data && !data.isAnonymous && data.accessToken) {
                            return JSON.stringify({
                                token: data.accessToken,
                                clientToken: '',
                                expires: data.accessTokenExpirationTimestampMs || 0,
                                product
                            });
                        }
                    }
                    return null;
                } catch {
                    return null;
                }
            })()
            """;

        var bearer = capturedSpotifyBearer;
        var clientToken = capturedSpotifyClientToken;
        DateTimeOffset? expiresAt = DateTimeOffset.UtcNow.AddMinutes(50);

        var raw = await Browser.ExecuteScriptAsync(probeScript);
        var json = UnwrapScriptString(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            using var doc = JsonDocument.Parse(json);
            var jsBearer = ReadString(doc.RootElement, "token");
            if (!string.IsNullOrWhiteSpace(jsBearer))
                bearer = jsBearer;
            var jsClient = ReadString(doc.RootElement, "clientToken");
            if (!string.IsNullOrWhiteSpace(jsClient))
                clientToken = jsClient;
            if (doc.RootElement.TryGetProperty("expires", out var expProp) && expProp.TryGetInt64(out var ms) && ms > 0)
                expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            var product = ReadString(doc.RootElement, "product");
            if (!string.IsNullOrWhiteSpace(product)) spotifyProduct = product;
        }

        if (string.IsNullOrWhiteSpace(bearer) || string.IsNullOrWhiteSpace(clientToken))
            return null;

        return new StreamingSession(
            StreamingProvider.Spotify,
            bearer,
            SecondaryToken: clientToken,
            ExpiresAt: expiresAt);
    }

    // Only a Spotify Premium account can sign in: Spotify plays full songs in Rise through its player API, which it
    // opens to Premium accounts alone. With a free account the user is offered to use another.
    private async Task<bool> AcceptSpotifyPlanAsync(StreamingSession session)
    {
        if (session.AccessToken == refusedSpotifyToken) return false;
        var plan = SpotifyAccountParser.PlanFromProduct(spotifyProduct);
        if (plan == SpotifyPlan.Unknown)
        {
            var now = DateTimeOffset.UtcNow;
            planWaitStarted ??= now;
            if (now - planWaitStarted < PlanFromPageWait || now < nextPlanCheck)
            {
                Show(StreamingSignInStage.Checking);
                return false;
            }
            nextPlanCheck = now + PlanRetryInterval;
            plan = await StreamingShell.Client.SpotifyPlanAsync(session);
        }
        switch (plan)
        {
            case SpotifyPlan.Premium:
                return true;
            case SpotifyPlan.Free:
                refusedSpotifyToken = session.AccessToken;
                pollTimer.Stop();
                Show(StreamingSignInStage.NeedsPremium, Strings.Get("StreamingSignIn_NeedsPremiumText"));
                return false;
            default:
                // Neither the page nor Spotify said yet; the page is watched every second, Spotify asked twice a minute.
                Show(StreamingSignInStage.Checking, Strings.Get("StreamingSignIn_PlanRetry"));
                return false;
        }
    }

    private void ForgetCapturedTokens()
    {
        capturedSpotifyBearer = null;
        capturedSpotifyClientToken = null;
        spotifyProduct = "";
        planWaitStarted = null;
        sessionFound = null;
    }

    // Signs the service's page out, so that it asks who to sign in.
    private async Task UseOtherAccountAsync()
    {
        isLeavingPage = true;
        Show(StreamingSignInStage.Connecting);
        try
        {
            var core = Browser.CoreWebView2;
            string[] sites = provider == StreamingProvider.Spotify
                ? ["https://open.spotify.com", "https://accounts.spotify.com", "https://www.spotify.com"]
                : ["https://music.apple.com", "https://authorize.music.apple.com", "https://idmsa.apple.com", "https://appleid.apple.com"];
            foreach (var site in sites)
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

    private async Task<StreamingSession?> TryCaptureAppleMusicAsync(Uri currentUri)
    {
        if (!currentUri.Host.Contains("music.apple.com", StringComparison.OrdinalIgnoreCase))
            return null;

        var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync("https://music.apple.com");
        var userTokenCookie = cookies.FirstOrDefault(c => c.Name == "media-user-token")?.Value;

        const string script = """
            (() => {
                try {
                    const mk = window.MusicKit && window.MusicKit.getInstance ? window.MusicKit.getInstance() : null;
                    if (!mk) return null;
                    return JSON.stringify({
                        devToken: mk.developerToken || '',
                        userToken: mk.musicUserToken || '',
                        storefront: mk.storefrontId || 'us'
                    });
                } catch {
                    return null;
                }
            })()
            """;

        var raw = await Browser.ExecuteScriptAsync(script);
        var json = UnwrapScriptString(raw);
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var devToken = ReadString(doc.RootElement, "devToken");
        var userToken = ReadString(doc.RootElement, "userToken");
        if (string.IsNullOrWhiteSpace(userToken))
            userToken = userTokenCookie ?? string.Empty;

        if (string.IsNullOrWhiteSpace(devToken) || string.IsNullOrWhiteSpace(userToken))
            return null;

        var storefront = ReadString(doc.RootElement, "storefront", "us");
        return new StreamingSession(
            StreamingProvider.AppleMusic,
            AccessToken: devToken,
            SecondaryToken: userToken,
            Storefront: storefront);
    }

    private static string? UnwrapScriptString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "null") return null;
        try
        {
            return JsonSerializer.Deserialize(raw, AppJsonContext.Default.String);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonElement element, string propertyName, string fallback = "") =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? fallback
            : fallback;
}
