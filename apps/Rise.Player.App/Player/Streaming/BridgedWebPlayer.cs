using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// A music service's own web player, run in an invisible WebView2 element and driven through a bridge script injected
/// into its page. The service's player streams and decrypts the audio with the browser's licensed DRM module; this class
/// never touches the audio. The browser takes a few hundred megabytes, so its element is only created when the player
/// starts, and it can be let go again. It lives in a container in the window, and every call runs on the UI thread.
/// </summary>
internal abstract class BridgedWebPlayer<TMessage> : IDisposable where TMessage : class
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(8);

    private readonly Panel container;
    private readonly DispatcherQueue dispatcher;
    private WebView2? host;
    private CoreWebView2? core;
    private Task? initialization;
    private bool disposed;

    public event EventHandler<TMessage>? MessageReceived;

    protected BridgedWebPlayer(Panel container)
    {
        this.container = container;
        dispatcher = container.DispatcherQueue;
    }

    /// <summary>The service's name, for messages and the log.</summary>
    protected abstract string ServiceName { get; }

    /// <summary>The embedded resource holding the bridge script.</summary>
    protected abstract string BridgeResourceName { get; }

    /// <summary>The global object the bridge script defines on the page; commands are its methods.</summary>
    protected abstract string BridgeObject { get; }

    /// <summary>The only host whose page may post messages to the app.</summary>
    protected abstract string PageHost { get; }

    /// <summary>The page the player starts on.</summary>
    protected abstract string StartUrl();

    protected abstract bool TryParse(string json, [NotNullWhen(true)] out TMessage? message);

    /// <summary>Loads the player page again.</summary>
    protected virtual void Restart(CoreWebView2 core) => core.Reload();

    /// <summary>Called on the UI thread each time a page has loaded.</summary>
    protected virtual Task OnPageLoadedAsync(CoreWebView2 core) => Task.CompletedTask;

    /// <summary>Starts the player page, or reloads it so it picks up a session signed in since it loaded.</summary>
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
        if (reload) Restart(core!);
    });

    /// <summary>
    /// Closes the player's browser, which starts again on the next <see cref="StartAsync"/>. <paramref name="mayRelease"/>
    /// is asked on the UI thread, where nothing else can start the player at the same time.
    /// </summary>
    public Task ReleaseAsync(Func<bool> mayRelease) => OnUiThreadAsync(() =>
    {
        // A player that is still starting is left alone; it is asked again after its first use.
        if (disposed || initialization is not { IsCompleted: true } || !mayRelease()) return Task.CompletedTask;
        CloseBrowser();
        AppLog.Append("streaming.log", $"{ServiceName} player closed while unused.");
        return Task.CompletedTask;
    });

    private async Task InitializeAsync()
    {
        // A start that failed part-way leaves its element behind.
        CloseBrowser();
        host = new WebView2 { IsTabStop = false };
        AutomationProperties.SetAccessibilityView(host, AccessibilityView.Raw);
        // WebView2 can only start once its element is in the window's live tree.
        var loaded = LoadedAsync(host);
        container.Children.Add(host);
        await loaded;
        await host.EnsureCoreWebView2Async(await StreamingWebEnvironment.GetAsync());
        ObjectDisposedException.ThrowIf(disposed, this);

        core = host.CoreWebView2;
        BlockPictures(core);
        core.NavigationCompleted += OnNavigationCompleted;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnWebMessageReceived;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(HidePageScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ReadBridgeScript());
        core.Navigate(StartUrl());
    }

    private async void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _ = TrimMemoryAsync();
        // An error status still comes with a page of the service; without any status there is none.
        if (!args.IsSuccess && args.HttpStatusCode == 0) return;
        try
        {
            await OnPageLoadedAsync(sender);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The player was closed meanwhile.
        }
    }

    // Starting the page leaves a lot behind that it does not need again. The browser gives memory back when its target
    // is lowered, so that is done once the page has settled.
    private async Task TrimMemoryAsync()
    {
        await Task.Delay(SettleDelay);
        if (core is not { } browser) return;
        try
        {
            browser.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            browser.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The player was closed meanwhile.
        }
    }

    // Nobody sees the page, so it is not laid out or painted. Its scripts, and the audio they play, are unaffected.
    private const string HidePageScript = """
        if (window.top === window) {
            const sheet = new CSSStyleSheet();
            sheet.replaceSync('body { display: none !important; }');
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
        }
        """;

    // Pictures and fonts would be downloaded and decoded only to be hidden.
    private static void BlockPictures(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font);
        core.WebResourceRequested += static (sender, args) =>
            args.Response = sender.Environment.CreateWebResourceResponse(null, 204, "No Content", string.Empty);
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        // Only the service's own page may talk to the player; anything else it navigates to is ignored.
        if (!Uri.TryCreate(args.Source, UriKind.Absolute, out var source) ||
            !source.Host.Equals(PageHost, StringComparison.OrdinalIgnoreCase))
            return;
        if (TryParse(args.WebMessageAsJson, out var message))
            MessageReceived?.Invoke(this, message);
    }

    /// <summary>Calls one of the bridge's commands, such as <c>play()</c>, if the page has loaded it.</summary>
    protected Task CallAsync(string call) => OnUiThreadAsync(async () =>
    {
        if (disposed || core is null) return;
        await core.ExecuteScriptAsync($"window.{BridgeObject} && window.{BridgeObject}.{call};");
    });

    protected static string Quote(string value) => JsonSerializer.Serialize(value, AppJsonContext.Default.String);

    protected static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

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
        if (!queued) completion.SetException(new InvalidOperationException($"The {ServiceName} player is shutting down."));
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

    private string ReadBridgeScript()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BridgeResourceName)
            ?? throw new InvalidOperationException($"The {ServiceName} bridge script is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CloseBrowser();
    }

    private void CloseBrowser()
    {
        if (core is not null)
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            core.NavigationCompleted -= OnNavigationCompleted;
        }
        core = null;
        initialization = null;
        if (host is null) return;
        try
        {
            container.Children.Remove(host);
            host.Close();
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Closing the {ServiceName} player failed: {ex.Message}");
        }
        host = null;
    }
}
