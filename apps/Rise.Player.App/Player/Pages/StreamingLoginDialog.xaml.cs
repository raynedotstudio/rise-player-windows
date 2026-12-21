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
    private readonly StreamingProvider provider;
    private readonly DispatcherQueueTimer pollTimer;
    private string? capturedSpotifyBearer;
    private string? capturedSpotifyClientToken;
    private bool probingSession;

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
                        window.__riseSpotifyAuth = { bearer: '', clientToken: '' };
                        const origFetch = window.fetch;
                        window.fetch = function(input, init) {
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
                            return origFetch.apply(this, arguments);
                        };
                    })();
                    """);

                core.AddWebResourceRequestedFilter("https://api.spotify.com/*", CoreWebView2WebResourceContext.All);
                core.AddWebResourceRequestedFilter("https://api-partner.spotify.com/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnSpotifyWebResourceRequested;
            }

            var loginUrl = provider == StreamingProvider.AppleMusic
                ? "https://music.apple.com/us/browse"
                : "https://accounts.spotify.com/en/login?continue=https%3A%2F%2Fopen.spotify.com%2F";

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
        if (args.IsSuccess) ViewModel.ErrorMessage = "";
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
                    if (hooked && hooked.bearer) {
                        return JSON.stringify({ token: hooked.bearer, clientToken: hooked.clientToken || '', expires: 0 });
                    }
                    const el = document.getElementById('session');
                    if (el && el.textContent) {
                        const data = JSON.parse(el.textContent);
                        if (data && !data.isAnonymous && data.accessToken) {
                            return JSON.stringify({
                                token: data.accessToken,
                                clientToken: '',
                                expires: data.accessTokenExpirationTimestampMs || 0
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
            var jsBearer = doc.RootElement.ReadString("token");
            if (!string.IsNullOrWhiteSpace(jsBearer))
                bearer = jsBearer;
            var jsClient = doc.RootElement.ReadString("clientToken");
            if (!string.IsNullOrWhiteSpace(jsClient))
                clientToken = jsClient;
            if (doc.RootElement.TryGetProperty("expires", out var expProp) && expProp.TryGetInt64(out var ms) && ms > 0)
                expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(ms);
        }

        if (string.IsNullOrWhiteSpace(bearer) || string.IsNullOrWhiteSpace(clientToken))
            return null;

        return new StreamingSession(
            StreamingProvider.Spotify,
            bearer,
            SecondaryToken: clientToken,
            ExpiresAt: expiresAt);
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
        var devToken = doc.RootElement.ReadString("devToken");
        var userToken = doc.RootElement.ReadString("userToken");
        if (string.IsNullOrWhiteSpace(userToken))
            userToken = userTokenCookie ?? string.Empty;

        if (string.IsNullOrWhiteSpace(devToken) || string.IsNullOrWhiteSpace(userToken))
            return null;

        var storefront = doc.RootElement.ReadString("storefront", "us");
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
}
