using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// The Apple Music web player as the playback engine sees it: typed commands in, bridge messages out.
/// </summary>
internal interface IAppleMusicWebPlayer : IDisposable
{
    event EventHandler<AppleMusicBridgeMessage>? MessageReceived;

    /// <summary>Starts the player page, or reloads it so it picks up a session signed in since it loaded.</summary>
    Task StartAsync(bool reload);

    /// <summary>Starts the browser's DRM module ahead of the first song, which otherwise waits several seconds for it.</summary>
    Task WarmUpAsync();

    /// <summary>Queues and starts a song, or a radio station that keeps choosing songs.</summary>
    Task LoadAsync(string requestId, AppleMusicItemKind kind, string id);
    Task PlayAsync();
    Task PauseAsync();
    /// <summary>Moves a station on to its next song.</summary>
    Task SkipAsync();
    Task StopAsync();
    Task SeekAsync(TimeSpan position);
    Task SetVolumeAsync(double volume);
}

/// <summary>
/// Runs music.apple.com in an invisible WebView2 element and drives Apple's own MusicKit player through
/// AppleMusicBridge.js. Apple's player streams and decrypts the audio with the browser's licensed DRM module; this
/// class never touches the audio. The element must stay in the live XAML tree, and every call runs on its UI thread.
/// </summary>
internal sealed class AppleMusicWebPlayer : IAppleMusicWebPlayer
{
    private const string BridgeResourceName = "Rise.AppleMusicBridge.js";
    private const string PlayerUrl = "https://music.apple.com/{0}/browse";

    private readonly WebView2 host;
    private readonly DispatcherQueue dispatcher;
    private CoreWebView2? core;
    private Task? initialization;
    private bool disposed;

    public event EventHandler<AppleMusicBridgeMessage>? MessageReceived;

    internal AppleMusicWebPlayer(WebView2 host)
    {
        this.host = host;
        dispatcher = host.DispatcherQueue;
    }

    public Task StartAsync(bool reload) => OnUiThreadAsync(async () =>
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (initialization is null || initialization.IsFaulted)
        {
            initialization = InitializeAsync();
            await initialization;
            return;
        }
        await initialization;
        if (reload) core!.Reload();
    });

    public Task WarmUpAsync() => CallAsync("warmUp()");
    public Task LoadAsync(string requestId, AppleMusicItemKind kind, string id) =>
        CallAsync($"load({Quote(requestId)}, {Quote(kind == AppleMusicItemKind.Station ? "station" : "song")}, {Quote(id)})");
    public Task PlayAsync() => CallAsync("play()");
    public Task PauseAsync() => CallAsync("pause()");
    public Task SkipAsync() => CallAsync("skip()");
    public Task StopAsync() => CallAsync("stop()");
    public Task SeekAsync(TimeSpan position) => CallAsync($"seek({Number(Math.Max(0, position.TotalSeconds))})");
    public Task SetVolumeAsync(double volume) => CallAsync($"setVolume({Number(Math.Clamp(volume, 0, 1))})");

    private async Task InitializeAsync()
    {
        // WebView2 can only start once its element is in the window's live tree.
        if (!host.IsLoaded) await LoadedAsync(host);
        await host.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
        ObjectDisposedException.ThrowIf(disposed, this);

        core = host.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnWebMessageReceived;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ReadBridgeScript());

        var storefront = StreamingSessionStore.Load(StreamingProvider.AppleMusic)?.Storefront;
        core.Navigate(string.Format(CultureInfo.InvariantCulture, PlayerUrl,
            string.IsNullOrWhiteSpace(storefront) ? AppleMusicLink.DefaultStorefront : storefront));
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        // Only Apple's page may talk to the player; anything else it navigates to is ignored.
        if (!Uri.TryCreate(args.Source, UriKind.Absolute, out var source) ||
            !source.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase))
            return;
        if (AppleMusicBridgeMessage.TryParse(args.WebMessageAsJson, out var message))
            MessageReceived?.Invoke(this, message);
    }

    private Task CallAsync(string call) => OnUiThreadAsync(async () =>
    {
        if (disposed || core is null) return;
        await core.ExecuteScriptAsync($"window.__riseAppleMusic && window.__riseAppleMusic.{call};");
    });

    private Task OnUiThreadAsync(Func<Task> action)
    {
        if (dispatcher.HasThreadAccess) return action();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = dispatcher.TryEnqueue(async () =>
        {
            try
            {
                await action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        if (!queued) completion.SetException(new InvalidOperationException("The Apple Music player is shutting down."));
        return completion.Task;
    }

    private static Task LoadedAsync(FrameworkElement element)
    {
        var loaded = new TaskCompletionSource();
        void OnLoaded(object sender, RoutedEventArgs args)
        {
            element.Loaded -= OnLoaded;
            loaded.TrySetResult();
        }
        element.Loaded += OnLoaded;
        return loaded.Task;
    }

    private static string ReadBridgeScript()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BridgeResourceName)
            ?? throw new InvalidOperationException("The Apple Music bridge script is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value, AppJsonContext.Default.String);

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (core is null) return;
        try
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            host.Close();
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Closing the Apple Music player failed: {ex.Message}");
        }
        core = null;
    }
}
