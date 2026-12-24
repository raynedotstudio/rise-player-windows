using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Rise.Player.Extensions;

namespace Rise.App.Player.Extensions;

// Runs a native extension (a library exporting rise_extension_entry; see native/rise-extension) behind
// the same ExtensionHost a .NET extension gets, so the rest of the player cannot tell them apart.
// The ABI's two C tables are mirrored below; payloads cross as UTF-8 JSON in both directions.
internal sealed unsafe class NativeExtension
{
    internal const uint AbiVersion = 1;
    private const string EntryPoint = "rise_extension_entry";

    [StructLayout(LayoutKind.Sequential)]
    private struct HostTable
    {
        public uint AbiVersion;
        public nint Context;
        public byte* DataFolder;
        public delegate* unmanaged<nint, byte*, byte*, void> Raise;
        public delegate* unmanaged<nint, byte*, void> Subscribe;
        public delegate* unmanaged<nint, byte*, void> Handle;
        public delegate* unmanaged<nint, byte*, byte*, ulong, void> Request;
        public delegate* unmanaged<nint, byte*, void> AddMenuItem;
        public delegate* unmanaged<nint, ulong, byte*, void> Complete;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApiTable
    {
        public uint AbiVersion;
        public delegate* unmanaged<HostTable*, nint> Create;
        public delegate* unmanaged<nint, byte*, byte*, ulong, void> Invoke;
        public delegate* unmanaged<nint, byte*, byte*, void> OnEvent;
        public delegate* unmanaged<nint, ulong, byte*, void> OnReply;
        public delegate* unmanaged<nint, void> Destroy;
    }

    // Loaded libraries are never unloaded, like .NET extension contexts, so instances live for the process.
    private static readonly List<NativeExtension> Alive = new();

    private readonly ExtensionHost host;
    private readonly ApiTable api;
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<JsonElement?>> pending = new();
    private readonly HostTable* table;
    private GCHandle self;
    private nint instance;
    private long nextToken;

    private NativeExtension(ExtensionHost host, ApiTable api)
    {
        this.host = host;
        this.api = api;
        self = GCHandle.Alloc(this);
        table = (HostTable*)NativeMemory.AllocZeroed((nuint)sizeof(HostTable));
        table->AbiVersion = AbiVersion;
        table->Context = GCHandle.ToIntPtr(self);
        table->DataFolder = Utf8StringMarshaller.ConvertToUnmanaged(host.DataFolder);
        table->Raise = &OnRaise;
        table->Subscribe = &OnSubscribe;
        table->Handle = &OnHandle;
        table->Request = &OnRequest;
        table->AddMenuItem = &OnAddMenuItem;
        table->Complete = &OnComplete;
    }

    // Loads the library and creates the extension on the UI thread, where the player's menus and
    // events expect registrations to happen. Throws InvalidDataException when it cannot start.
    internal static void Load(string libraryPath, ExtensionHost host)
    {
        var library = NativeLibrary.Load(libraryPath);
        if (!NativeLibrary.TryGetExport(library, EntryPoint, out var export))
            throw new InvalidDataException($"The extension does not export {EntryPoint}.");
        var api = ((delegate* unmanaged<ApiTable*>)export)();
        if (api == null || api->AbiVersion != AbiVersion)
            throw new InvalidDataException($"The extension was built for native extension ABI {(api == null ? 0 : api->AbiVersion)}; this app supports {AbiVersion}.");
        if (api->Create == null || api->Invoke == null || api->OnEvent == null || api->OnReply == null || api->Destroy == null)
            throw new InvalidDataException("The extension's entry table is incomplete.");

        var extension = new NativeExtension(host, *api);
        ExtensionLoader.RunOnUi(extension.Start);
        lock (Alive) Alive.Add(extension);
    }

    private void Start()
    {
        instance = api.Create(table);
        if (instance == 0) throw new InvalidDataException("The extension refused to start.");
    }

    private Task<JsonElement?> InvokeAsync(string name, JsonElement? payload)
    {
        var token = (ulong)Interlocked.Increment(ref nextToken);
        var completion = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[token] = completion;
        using (var utf8Name = new Utf8(name))
        using (var utf8Payload = new Utf8(Serialize(payload)))
            api.Invoke(instance, utf8Name.Pointer, utf8Payload.Pointer, token);
        return completion.Task;
    }

    private void Deliver(string name, JsonElement? payload)
    {
        using var utf8Name = new Utf8(name);
        using var utf8Payload = new Utf8(Serialize(payload));
        api.OnEvent(instance, utf8Name.Pointer, utf8Payload.Pointer);
    }

    private void Reply(ulong token, JsonElement? result)
    {
        using var utf8Result = new Utf8(Serialize(result));
        api.OnReply(instance, token, utf8Result.Pointer);
    }

    // ---- Calls from the extension. Each runs the player side on the UI thread and never throws back into native code.

    [UnmanagedCallersOnly]
    private static void OnRaise(nint context, byte* name, byte* payload) =>
        Dispatch(context, name, payload, static (extension, n, p) => extension.host.Raise(n, p));

    [UnmanagedCallersOnly]
    private static void OnSubscribe(nint context, byte* name) =>
        Dispatch(context, name, null, static (extension, n, _) =>
            extension.host.Subscribe(n, payload => Guard(() => extension.Deliver(n, payload))));

    [UnmanagedCallersOnly]
    private static void OnHandle(nint context, byte* name) =>
        Dispatch(context, name, null, static (extension, n, _) =>
            extension.host.Handle(n, payload => extension.InvokeAsync(n, payload)));

    [UnmanagedCallersOnly]
    private static void OnRequest(nint context, byte* name, byte* payload, ulong token) =>
        Dispatch(context, name, payload, (extension, n, p) =>
            _ = extension.host.Request(n, p).ContinueWith(
                task => Guard(() => extension.Reply(token, task.IsCompletedSuccessfully ? task.Result : null)),
                TaskScheduler.Default));

    [UnmanagedCallersOnly]
    private static void OnAddMenuItem(nint context, byte* itemJson) =>
        Dispatch(context, null, itemJson, static (extension, _, item) =>
        {
            if (MenuItemFrom(item) is { } menuItem) extension.host.AddMenuItem(menuItem);
        });

    [UnmanagedCallersOnly]
    private static void OnComplete(nint context, ulong token, byte* result) => Guard(() =>
    {
        if (From(context) is { } extension && extension.pending.TryRemove(token, out var completion))
            completion.TrySetResult(Parse(result));
    });

    // Reads the arguments now (they are borrowed for this call only), then runs the action on the UI thread.
    private static void Dispatch(nint context, byte* name, byte* payload, Action<NativeExtension, string, JsonElement?> action) => Guard(() =>
    {
        if (From(context) is not { } extension) return;
        var text = name == null ? string.Empty : Utf8StringMarshaller.ConvertToManaged(name) ?? string.Empty;
        var json = Parse(payload);
        ExtensionLoader.Post(() => Guard(() => action(extension, text, json)));
    });

    private static NativeExtension? From(nint context) =>
        context == 0 ? null : GCHandle.FromIntPtr(context).Target as NativeExtension;

    private static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLog.Append("extensions.log", $"Native extension call failed\n{ex}\n"); }
    }

    // {"title", "command", "glyph"?: hex code point, "shortcut"?: {"key", "ctrl"?, "shift"?}}
    private static ExtensionMenuItem? MenuItemFrom(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } item) return null;
        var title = Text(item, "title");
        var command = Text(item, "command");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(command)) return null;
        ExtensionShortcut? shortcut = null;
        if (item.TryGetProperty("shortcut", out var keys) && keys.ValueKind == JsonValueKind.Object && Text(keys, "key") is { Length: > 0 } key)
            shortcut = new ExtensionShortcut(key, Flag(keys, "ctrl"), Flag(keys, "shift"));
        return new ExtensionMenuItem(title, command, ExtensionPackages.Glyph(Text(item, "glyph")), shortcut);

        static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static bool Flag(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private static JsonElement? Parse(byte* json)
    {
        if (json == null) return null;
        try
        {
            using var document = JsonDocument.Parse(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(json).ToArray());
            return document.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    private static string? Serialize(JsonElement? json) => json?.GetRawText();

    // A NUL-terminated UTF-8 copy of a string, freed on dispose. A null string is a null pointer.
    private readonly struct Utf8 : IDisposable
    {
        internal readonly byte* Pointer;

        internal Utf8(string? text) => Pointer = text is null ? null : Utf8StringMarshaller.ConvertToUnmanaged(text);

        public void Dispose() => Utf8StringMarshaller.Free(Pointer);
    }
}
