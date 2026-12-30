using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Rise.Player.Extensions;

namespace Rise.App.Player.Extensions;

// Puts a native extension behind the same ExtensionHost a .NET extension gets, so the rest of the player cannot tell them
// apart. The shared core loads it and speaks its ABI; this passes on what it asks to the UI thread.
internal sealed class NativeExtension
{
    private readonly ExtensionHost host;
    private readonly RiseNativeExtension native;
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<JsonElement?>> pending = new();
    private long lastToken;

    private NativeExtension(string libraryPath, ExtensionHost host)
    {
        this.host = host;
        native = new RiseNativeExtension(libraryPath, host.DataFolder, OnAsked);
    }

    // Loads the library and creates the extension on the UI thread, where the player's menus and events expect
    // registrations to happen. Throws when it cannot start.
    internal static void Load(string libraryPath, ExtensionHost host)
    {
        var extension = new NativeExtension(libraryPath, host);
        ExtensionLoader.RunOnUi(extension.native.Start);
    }

    private Task<JsonElement?> InvokeAsync(string name, JsonElement? payload)
    {
        var token = (ulong)Interlocked.Increment(ref lastToken);
        var completion = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[token] = completion;
        try
        {
            native.Invoke(name, payload?.GetRawText(), token);
        }
        catch (Exception ex)
        {
            pending.TryRemove(token, out _);
            completion.TrySetException(ex);
        }
        return completion.Task;
    }

    // Comes on any thread.
    private void OnAsked(RiseExtensionAsked asked, string name, string? json, ulong token)
    {
        if (asked == RiseExtensionAsked.Complete)
        {
            if (pending.TryRemove(token, out var completion)) completion.TrySetResult(Parse(json));
            return;
        }
        ExtensionLoader.Post(() => Guard(() => CarryOut(asked, name, Parse(json), token)));
    }

    private void CarryOut(RiseExtensionAsked asked, string name, JsonElement? json, ulong token)
    {
        switch (asked)
        {
            case RiseExtensionAsked.Raise:
                host.Raise(name, json);
                break;
            case RiseExtensionAsked.Subscribe:
                host.Subscribe(name, payload => Guard(() => native.Deliver(name, payload?.GetRawText())));
                break;
            case RiseExtensionAsked.Handle:
                host.Handle(name, payload => InvokeAsync(name, payload));
                break;
            case RiseExtensionAsked.Request:
                _ = host.Request(name, json).ContinueWith(
                    task => Guard(() => native.Reply(token, task.IsCompletedSuccessfully ? task.Result?.GetRawText() : null)),
                    TaskScheduler.Default);
                break;
            case RiseExtensionAsked.AddMenuItem when json?.Deserialize(CoreCall.Json.NativeMenuItem) is { } item:
                host.AddMenuItem(new ExtensionMenuItem(item.Title, item.Command, item.Glyph,
                    item.Shortcut is { } keys ? new ExtensionShortcut(keys.Key, keys.Ctrl, keys.Shift) : null));
                break;
        }
    }

    private static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLog.Append("extensions.log", $"Native extension call failed\n{ex}\n"); }
    }

    private static JsonElement? Parse(string? json)
    {
        if (json is null) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }
}
