using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.App.Player.Extensions;

// The IExtensionHost given to one loaded extension. Handlers are registered by name, and the player calls them through Invoke.
internal sealed class ExtensionHost : IExtensionHost
{
    private readonly string extensionId;
    private readonly Dictionary<string, Func<JsonElement?, Task<JsonElement?>>> handlers = new(StringComparer.Ordinal);

    internal ExtensionHost(string extensionId) => this.extensionId = extensionId;

    public string DataFolder
    {
        get
        {
            var folder = ExtensionStore.DataFolderFor(extensionId);
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    // Raised events are forwarded to the player through this event.
    internal event Action<string, JsonElement?>? Raised;

    public void Handle(string name, Func<JsonElement?, Task<JsonElement?>> handler) => handlers[name] = handler;

    // Menu entries this extension has registered, in registration order. Shown by the player's Extensions menu.
    public void AddMenuItem(ExtensionMenuItem item) => ExtensionMenuRegistry.Add(this, item);

    public void Raise(string name, JsonElement? payload = null) => Raised?.Invoke(name, payload);

    // Player services extensions can request. Registered once at startup by the player.
    internal static readonly Dictionary<string, Func<JsonElement?, Task<JsonElement?>>> Services = new(StringComparer.Ordinal);

    // Player objects extensions can take. A UIElement cannot travel as JSON, so it is handed over through this table.
    internal static readonly Dictionary<string, Func<object?>> Providers = new(StringComparer.Ordinal);

    public object? Take(string name) => Providers.TryGetValue(name, out var provider) ? provider() : null;

    public Task<JsonElement?> Request(string name, JsonElement? payload = null) =>
        Services.TryGetValue(name, out var service) ? service(payload) : Task.FromResult<JsonElement?>(null);

    // Slots are filled by the player. Only known slots are accepted, and the content must be a UIElement.
    public void AttachView(string slot, object content)
    {
        if (content is not Microsoft.UI.Xaml.UIElement element) return;
        views[slot] = element;
        RaiseViewAttached(slot, element);
    }

    private readonly Dictionary<string, Microsoft.UI.Xaml.UIElement> views = new(StringComparer.Ordinal);

    internal Microsoft.UI.Xaml.UIElement? ViewOf(string slot) =>
        views.TryGetValue(slot, out var element) ? element : null;

    // Raised when an extension attaches a view. The latest view for a slot is replayed to late subscribers.
    internal event Action<string, Microsoft.UI.Xaml.UIElement>? ViewAttached
    {
        add
        {
            foreach (var (slot, element) in views) value?.Invoke(slot, element);
            viewAttached += value;
        }
        remove => viewAttached -= value;
    }

    private Action<string, Microsoft.UI.Xaml.UIElement>? viewAttached;

    internal void RaiseViewAttached(string slot, Microsoft.UI.Xaml.UIElement element) => viewAttached?.Invoke(slot, element);

    // Player events the extension can subscribe to. Published by the player; delivered as named events.
    private readonly Dictionary<string, List<Action<JsonElement?>>> subscribers = new(StringComparer.Ordinal);

    public void Subscribe(string name, Action<JsonElement?> callback)
    {
        if (!subscribers.TryGetValue(name, out var list)) subscribers[name] = list = new();
        list.Add(callback);
    }

    internal void Publish(string name, JsonElement? payload)
    {
        if (!subscribers.TryGetValue(name, out var list)) return;
        foreach (var callback in list.ToArray())
        {
            try
            {
                callback(payload);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Extension subscriber failed handling '{name}': {ex}");
            }
        }
    }

    // Calls a request the extension registered. Returns null when the extension does not handle it.
    internal Task<JsonElement?> Invoke(string name, JsonElement? payload) =>
        handlers.TryGetValue(name, out var handler) ? handler(payload) : Task.FromResult<JsonElement?>(null);

    internal bool Handles(string name) => handlers.ContainsKey(name);

    internal bool HasView(string slot) => views.ContainsKey(slot);

    internal bool Subscribes(string name) => subscribers.ContainsKey(name);

    internal string Id => extensionId;
}
