using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.App.Player.Extensions;

// Loads an installed extension by its [RiseExtension] attribute and gives it an ExtensionHost.
// Each load works from a fresh shadow copy, so the install folder can be replaced while the app runs.
internal static class ExtensionLoader
{
    // Captured on the UI thread at startup. Extensions build WinUI elements in Initialize, so it must run there.
    private static Microsoft.UI.Dispatching.DispatcherQueue? uiQueue;

    internal static void CaptureUiThread() => uiQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

    // Shows a background failure to the user on the UI thread. Falls back to a debug log if the UI is not ready yet.
    internal static void ReportFailure(Exception ex)
    {
        var queue = uiQueue;
        if (queue == null) { System.Diagnostics.Debug.WriteLine(ex); return; }
        queue.TryEnqueue(() => _ = Rise.App.Player.Services.ErrorDialog.ShowAsync(null, ex));
    }

    // Loads a .NET extension through its [RiseExtension] entry type. Null when the assembly has none.
    internal static LoadedExtension? Load(string id, string shadowFolder, string entry)
    {
        var entryPath = Path.Combine(shadowFolder, entry);
        var context = new ExtensionLoadContext(Path.GetDirectoryName(entryPath)!, shadowFolder);
        var assembly = context.LoadFromAssemblyPath(entryPath);

        var attribute = assembly.GetCustomAttribute<RiseExtensionAttribute>();
        if (attribute == null) return null;

        var instance = Activator.CreateInstance(attribute.EntryType) as IRiseExtension;
        if (instance == null) return null;

        var host = new ExtensionHost(id);
        RunOnUi(() => instance.Initialize(host));
        return new LoadedExtension(id, host);
    }

    // Loads a native extension (a library exporting rise_extension_entry) behind the same host.
    internal static LoadedExtension LoadNative(string id, string shadowFolder, string entry)
    {
        var host = new ExtensionHost(id);
        NativeExtension.Load(Path.Combine(shadowFolder, entry), host);
        return new LoadedExtension(id, host);
    }

    // Runs an action on the UI thread and waits for it. Blocking is safe because a background caller is never the UI thread.
    internal static void RunOnUi(Action action)
    {
        var queue = uiQueue;
        if (queue == null || queue.HasThreadAccess)
        {
            action();
            return;
        }

        using var done = new System.Threading.ManualResetEventSlim(false);
        Exception? failure = null;
        queue.TryEnqueue(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally { done.Set(); }
        });
        done.Wait();
        if (failure != null) throw failure;
    }

    // Runs an action on the UI thread without waiting: at once when already there, so registrations an
    // extension makes while it starts are in place before its load returns.
    internal static void Post(Action action)
    {
        var queue = uiQueue;
        if (queue == null || queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
    }

    // Each extension gets its own context, so a reinstalled build with the same assembly name can load
    // alongside the copy already in memory. The host's Rise.Player.Extensions contract is always shared
    // from the default context so the extension's interface types match the host's.
    private sealed class ExtensionLoadContext : AssemblyLoadContext
    {
        private readonly string[] searchFolders;

        public ExtensionLoadContext(params string[] searchFolders) : base(isCollectible: false)
        {
            this.searchFolders = searchFolders;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Host-provided assemblies (the contract, WinUI, the BCL) resolve from the default context first.
            try { return Default.LoadFromAssemblyName(assemblyName); }
            catch (FileNotFoundException) { }

            foreach (var folder in searchFolders)
            {
                var path = Path.Combine(folder, assemblyName.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
            }
            return null;
        }
    }
}

// An extension that has been initialised. Requests are sent through Invoke.
internal sealed record LoadedExtension(string Id, ExtensionHost Host)
{
    internal Task<JsonElement?> Invoke(string name, JsonElement? payload = null) => Host.Invoke(name, payload);
}
