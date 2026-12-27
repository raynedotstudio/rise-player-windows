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
/// The invisible WebView2 element that a music service's own web player runs in. The browser streams and decrypts the
/// audio with its licensed DRM module; the app never touches the audio. The shared core says what to do in it (see
/// <see cref="ServicePlayer"/>). The browser takes a few hundred megabytes, so its element only exists while the core
/// wants it. It lives in a container in the window, and everything happens on the UI thread, in the order it was asked.
/// </summary>
internal sealed class ServiceWebView(string service, Panel container) : IServiceWebView, IDisposable
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(8);

    private readonly DispatcherQueue dispatcher = container.DispatcherQueue;
    private ServicePlayer? player;
    private WebView2? host;
    private CoreWebView2? core;
    private bool disposed;
    private int trimVersion;

    /// <summary>Sets the player that is told what the pages do.</summary>
    internal void Attach(ServicePlayer servicePlayer) => player = servicePlayer;

    public Task StartAsync(string url, string script) => OnUiThreadAsync(() => InitializeAsync(url, script));

    public Task GoAsync(string url) => OnUiThreadAsync(() =>
    {
        core?.Navigate(url);
        return Task.CompletedTask;
    });

    public Task RunAsync(string script, bool startsItem) => OnUiThreadAsync(async () =>
    {
        if (core is null) return;
        // What starting a song leaves behind is tidied once it has settled.
        if (startsItem) _ = TrimMemoryAsync();
        await core.ExecuteScriptAsync(script);
    });

    public Task CloseAsync() => OnUiThreadAsync(() =>
    {
        CloseBrowser();
        return Task.CompletedTask;
    });

    private async Task InitializeAsync(string url, string script)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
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
        core.ProcessFailed += OnProcessFailed;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnWebMessageReceived;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        core.Navigate(url);
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _ = TrimMemoryAsync();
        // An error status still comes with a page of the service; without any status there is none.
        if (args.IsSuccess || args.HttpStatusCode != 0) player?.PageLoaded(sender.Source);
        // One that is cancelled has made way for another.
        else if (args.WebErrorStatus is not CoreWebView2WebErrorStatus.OperationCanceled) player?.PageLost($"Its page could not be loaded: {args.WebErrorStatus}.");
    }

    // The browser starts its smaller helpers again by itself. Without the page's own process there is nothing left.
    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        AppLog.Append("streaming.log", $"{service}: a browser process failed: {args.ProcessFailedKind}, {args.Reason}.");
        if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            player?.PageLost("The browser closed unexpectedly.");
    }

    // Starting the page, or a song, leaves a lot behind that is not needed again. The browser gives memory back when its
    // target is lowered, so that is done once things have settled.
    private async Task TrimMemoryAsync()
    {
        var version = ++trimVersion;
        await Task.Delay(SettleDelay);
        if (version != trimVersion || core is not { } browser) return;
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
        // The core only listens to the service's own page.
        player?.PageSaid(args.Source, args.WebMessageAsJson);
    }

    // Always queued, so that what was asked from different threads is done in order.
    private Task OnUiThreadAsync(Func<Task> action)
    {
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
        if (!queued) completion.SetException(new InvalidOperationException($"The {service} player is shutting down."));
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
            core.ProcessFailed -= OnProcessFailed;
        }
        core = null;
        if (host is null) return;
        try
        {
            container.Children.Remove(host);
            host.Close();
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Closing the {service} player failed: {ex.Message}");
        }
        host = null;
    }
}
