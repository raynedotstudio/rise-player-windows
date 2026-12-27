using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Rise.App.Player.Extensions;

// The loaded extensions, keyed by extension id. The player talks to extensions only through this registry and the generic
// Invoke and Publish calls. It holds no typed extension state.
internal static class ExtensionRegistry
{
    internal const string OpenPropertiesRequest = "amm.openForPath";
    internal const string OpenAlbumPropertiesRequest = "amm.openAlbum";
    internal const string FeedbackUriRequest = "github.feedbackUri";
    internal const string SaveRequest = "amm.saveRequest";
    internal const string DevicesExtensionId = "risems-ex-device-support";

    private static readonly object Sync = new();
    private static readonly Dictionary<string, LoadedExtension> loaded = new(StringComparer.Ordinal);

    internal static void Set(string extensionId, LoadedExtension? extension)
    {
        lock (Sync)
        {
            if (extension == null) loaded.Remove(extensionId);
            else loaded[extensionId] = extension;
        }
    }

    internal static bool IsLoaded(string extensionId)
    {
        lock (Sync) return loaded.ContainsKey(extensionId);
    }

    internal static bool HasDevices => IsLoaded(DevicesExtensionId);

    internal static Microsoft.UI.Xaml.UIElement? ViewOf(string extensionId, string slot) =>
        HostOf(extensionId)?.ViewOf(slot);

    // The host of a loaded extension, used to attach its views. Null when the extension is not loaded.
    internal static ExtensionHost? HostOf(string extensionId)
    {
        lock (Sync) return loaded.TryGetValue(extensionId, out var extension) ? extension.Host : null;
    }

    // Raised when any loaded extension raises an event for the player (for example a seek request). The player subscribes once.
    internal static event Action<string, JsonElement?>? EventRaised;

    internal static void RaiseEvent(string eventName, JsonElement? payload) => EventRaised?.Invoke(eventName, payload);

    // Calls a request on a loaded extension. Returns null when the extension is not loaded or does not handle the request.
    internal static Task<JsonElement?> Invoke(string extensionId, string request, JsonElement? payload = null)
    {
        ExtensionHost? host;
        lock (Sync) host = loaded.TryGetValue(extensionId, out var extension) ? extension.Host : null;
        return host is null ? Task.FromResult<JsonElement?>(null) : host.Invoke(request, payload);
    }

    // Calls a request on the first loaded extension that handles it. Returns null when none does.
    internal static async Task<JsonElement?> InvokeFirst(string request, JsonElement? payload = null)
    {
        foreach (var extension in Snapshot())
        {
            var result = await extension.Invoke(request, payload);
            if (result != null) return result;
        }
        return null;
    }

    // True when at least one loaded extension handles the request.
    internal static bool Handles(string request) => Snapshot().Any(extension => extension.Host.Handles(request));

    internal static bool CanOpenProperties => Handles(OpenPropertiesRequest);

    internal static Task<JsonElement?> OpenPropertiesForPathAsync(string path) =>
        InvokeFirst(OpenPropertiesRequest, JsonSerializer.SerializeToElement(new PathPayload(path), AppJsonContext.Default.PathPayload));

    internal static bool CanOpenAlbumProperties => Handles(OpenAlbumPropertiesRequest);

    internal static Task<JsonElement?> OpenAlbumPropertiesAsync(IReadOnlyList<string> paths) =>
        InvokeFirst(OpenAlbumPropertiesRequest, JsonSerializer.SerializeToElement(new PathsPayload([.. paths]), AppJsonContext.Default.PathsPayload));

    // Asks an extension for a link (for example the feedback page) and opens it. Returns false when none is provided.
    internal static async Task<bool> OpenLinkAsync(string request)
    {
        var result = await InvokeFirst(request);
        if (result is not { ValueKind: JsonValueKind.String } uri || uri.GetString() is not { } link) return false;
        var launched = await Windows.System.Launcher.LaunchUriAsync(new Uri(link));
        return launched;
    }

    // True when at least one loaded extension declares a sidebar, so the player can offer it. The view itself may be created later.
    internal static bool HasSidebar => Handles(PlayerEvents.SidebarCapability);

    internal static IEnumerable<ExtensionHost> Hosts => Snapshot().Select(extension => extension.Host).ToArray();

    // True when any loaded extension listens to the event. Lets the player skip building payloads nobody reads.
    internal static bool HasSubscribers(string eventName)
    {
        lock (Sync)
        {
            foreach (var extension in loaded.Values)
                if (extension.Host.Subscribes(eventName)) return true;
            return false;
        }
    }

    // Delivers a player event to the subscribers of a loaded extension.
    internal static void Publish(string extensionId, string eventName, JsonElement? payload = null)
    {
        ExtensionHost? host;
        lock (Sync) host = loaded.TryGetValue(extensionId, out var extension) ? extension.Host : null;
        host?.Publish(eventName, payload);
    }

    // Delivers a player event to every loaded extension that subscribes to it. The player does not name any extension.
    internal static void Broadcast(string eventName, JsonElement? payload = null)
    {
        foreach (var extension in Snapshot()) extension.Host.Publish(eventName, payload);
    }

    private static LoadedExtension[] Snapshot()
    {
        lock (Sync) return loaded.Values.ToArray();
    }
}
