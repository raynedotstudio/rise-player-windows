using System;
using System.Diagnostics.CodeAnalysis;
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
/// A music service's own web player, run in an invisible WebView2 element and driven through a bridge script injected
/// into its page. The service's player streams and decrypts the audio with the browser's licensed DRM module; this class
/// never touches the audio. The element must stay in the live XAML tree, and every call runs on its UI thread.
/// </summary>
internal abstract class BridgedWebPlayer<TMessage> : IDisposable where TMessage : class
{
    private readonly WebView2 host;
    private readonly DispatcherQueue dispatcher;
    private CoreWebView2? core;
    private Task? initialization;
    private bool disposed;

    public event EventHandler<TMessage>? MessageReceived;

    protected BridgedWebPlayer(WebView2 host)
    {
        this.host = host;
        dispatcher = host.DispatcherQueue;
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
        if (reload) core!.Reload();
    });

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
        core.Navigate(StartUrl());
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
        if (core is null) return;
        try
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            host.Close();
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Closing the {ServiceName} player failed: {ex.Message}");
        }
        core = null;
    }
}
