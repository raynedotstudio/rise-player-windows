using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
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
    // Spotify in Rise needs Premium. The plan is read from what the page itself loads; only if the page has not said
    // within a few seconds is Spotify asked (see StreamingClient.SpotifyPlanAsync), and then no sooner than nextPlanCheck. A free
    // account's token is refused.
    private static readonly TimeSpan PlanFromPageWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PlanRetryInterval = TimeSpan.FromSeconds(15);
    private string spotifyProduct = "";
    private DateTimeOffset? planWaitStarted;
    private string? refusedSpotifyToken;
    private DateTimeOffset nextPlanCheck;
    // A message that outlasts the page loads after it (the reason a sign-in was refused).
    private string signInNotice = "";

    internal StreamingSession? ResultSession { get; private set; }

    public StreamingSignInViewModel ViewModel { get; }

    internal StreamingLoginDialog(StreamingProvider provider)
    {
        this.provider = provider;
        ViewModel = new StreamingSignInViewModel(provider);
        InitializeComponent();

        pollTimer = DispatcherQueue.CreateTimer();
        pollTimer.Interval = TimeSpan.FromMilliseconds(1000);
        pollTimer.Tick += async (_, _) => await TryCaptureSessionAsync();

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        FitToWindow();
        try
        {
            // The shared profile is the one the Apple Music player plays with, so signing in here enables full songs.
            await Browser.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
            var core = Browser.CoreWebView2;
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

            var loginUrl = provider == StreamingProvider.AppleMusic
                // Opens Apple's sign-in sheet straight away; any other page of the web player opens signed out.
                ? "https://music.apple.com/login"
                : SpotifyLoginUrl;

            Browser.Source = new Uri(loginUrl);
            pollTimer.Start();
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"The sign-in page couldn't open: {ex.Message}";
            ViewModel.IsLoading = false;
        }
    }

    // The sign-in page gets as much room as the window allows, from a narrow window up to a comfortable 680 x 540.
    private void FitToWindow()
    {
        if (XamlRoot is not { } root) return;
        Layout.Width = Math.Clamp(root.Size.Width - 96, 320, 680);
        BrowserCard.Height = Math.Clamp(root.Size.Height - 300, 320, 540);
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        pollTimer.Stop();
        if (Browser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.NavigationCompleted -= OnNavigationCompleted;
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
        ViewModel.IsLoading = true;
    }

    private async void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        ViewModel.IsLoading = false;
        // A redirect cancels the navigation it replaces; only a real failure is worth showing.
        if (args.IsSuccess) ViewModel.ErrorMessage = signInNotice;
        else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            ViewModel.ErrorMessage = "The sign-in page didn't load. Check your connection and try again.";
        await TryCaptureSessionAsync();
    }

    private async Task TryCaptureSessionAsync()
    {
        if (probingSession || ResultSession is not null || Browser.CoreWebView2 is null)
            return;

        probingSession = true;
        try
        {
            var currentUri = Browser.Source;
            if (currentUri is null) return;

            var captured = provider == StreamingProvider.Spotify
                ? await TryCaptureSpotifyAsync(currentUri)
                : await TryCaptureAppleMusicAsync(currentUri);
            if (captured is not null && provider == StreamingProvider.Spotify && !await AcceptSpotifyPlanAsync(captured))
                captured = null;

            if (captured is not null)
            {
                ResultSession = captured;
                pollTimer.Stop();
                Hide();
            }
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
    // opens to Premium accounts alone. A free account is signed out of the page so another can sign in.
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
                ViewModel.ErrorMessage = "";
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
                spotifyProduct = "";
                planWaitStarted = null;
                capturedSpotifyBearer = null;
                capturedSpotifyClientToken = null;
                signInNotice = "This Spotify account doesn't have Premium. Rise Player needs Spotify Premium to play Spotify songs. Sign in with a Premium account, or close this window.";
                ViewModel.ErrorMessage = signInNotice;
                await SignOutOfSpotifyPageAsync();
                return false;
            default:
                // Neither the page nor Spotify said yet; the page is watched every second, Spotify asked twice a minute.
                ViewModel.ErrorMessage = "Couldn't check your Spotify plan yet. Trying again in a moment.";
                return false;
        }
    }

    private async Task SignOutOfSpotifyPageAsync()
    {
        var cookies = Browser.CoreWebView2.CookieManager;
        foreach (var site in new[] { "https://open.spotify.com", "https://accounts.spotify.com", "https://www.spotify.com" })
            foreach (var cookie in await cookies.GetCookiesAsync(site))
                cookies.DeleteCookie(cookie);
        Browser.Source = new Uri(SpotifyLoginUrl);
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
