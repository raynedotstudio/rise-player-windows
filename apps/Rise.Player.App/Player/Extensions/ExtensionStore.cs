using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage.Pickers;

namespace Rise.App.Player.Extensions;

// Installs .rmpx packages into %LOCALAPPDATA%\Rise Media Player\Extensions\<id>\ and loads them at startup.
internal static class ExtensionStore
{
    // 3 added the core.call and core.ask services. Extensions made for 2 still work.
    private const int HostApiVersion = 3;
    private const string BundledFolderName = "BundledExtensions";
    private const string LoadLogFile = "extensions.log";

    internal static ExtensionPackages Packages { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rise Media Player", "Extensions"), HostApiVersion, line => AppLog.Append(LoadLogFile, line));

    // An extension the user removed stays removed until a newer version ships or the user installs it again.
    internal static void InstallBundled() => Packages.InstallBundled(Path.Combine(AppContext.BaseDirectory, BundledFolderName));

    // Registers the player services and loads every installed extension. Extensions register their own requests, views
    // and menu items.
    internal static void LoadInstalled()
    {
        Packages.Begin();
        PlayerHostServices.Register();
        CoreServices.Register();
        // Copying and checking the files takes most of the time and needs nothing from the other extensions, so it is
        // done for all of them at once. They then start one after another, in folder order.
        var prepared = Packages.Installed()
            .Select(extension => (extension.Id, Ready: Task.Run(() => Prepare(extension.Id))))
            .ToList();
        foreach (var (id, ready) in prepared)
        {
            var loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var extension = ready.GetAwaiter().GetResult() is { } files ? Start(id, files) : null;
            PerfLog.Measure($"extension {id} load", loadStarted);
            // Extensions raise player events (for example player.seek) that the player must act on.
            if (extension != null) extension.Host.Raised += ExtensionRegistry.RaiseEvent;
            ExtensionRegistry.Set(id, extension);
            AppLog.Append(LoadLogFile, $"Extension '{id}' loaded={extension != null} sidebar={extension?.Host.Handles(PlayerEvents.SidebarCapability) ?? false}");
        }
    }

    private static PreparedExtension? Prepare(string id)
    {
        try
        {
            return Packages.Prepare(id);
        }
        catch (Exception ex) when (ex is RiseCoreException or JsonException)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' failed its checks: {ex.Message}\n");
            return null;
        }
    }

    // Loads a prepared extension through its [RiseExtension] entry type, or its native entry point. Null when it fails.
    private static LoadedExtension? Start(string id, PreparedExtension prepared)
    {
        try
        {
            return prepared.Runtime == ExtensionRuntime.Native
                ? ExtensionLoader.LoadNative(id, prepared.Folder, prepared.Entry)
                : ExtensionLoader.Load(id, prepared.Folder, prepared.Entry);
        }
        catch (Exception ex)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' failed to load\n{ex}\n");
            return null;
        }
    }

    // Lets the user pick a .rmpx file. Returns its path, or null if the user cancelled.
    internal static async Task<string?> PickPackageAsync(IntPtr owner)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, owner);
        picker.FileTypeFilter.Add(".rmpx");
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
