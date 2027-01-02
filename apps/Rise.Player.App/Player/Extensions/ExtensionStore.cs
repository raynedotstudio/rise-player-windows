using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage.Pickers;

namespace Rise.App.Player.Extensions;

// Installs .rmpx packages into %LOCALAPPDATA%\Rise Media Player\Extensions\<id>\ and loads them at startup.
internal static class ExtensionStore
{
    private const string BundledFolderName = "BundledExtensions";
    private const string LoadLogFile = "extensions.log";

    internal static ExtensionPackages Packages { get; } = new(Path.Combine(
        AppFolders.Here.Local, "Rise Media Player", "Extensions"), line => AppLog.Append(LoadLogFile, line));

    // An extension the user removed stays removed until a newer version ships or the user installs it again.
    // Windows deletes the app's own folder with the app but leaves the extensions' one. So what was removed before that
    // folder was made was removed from an earlier install, and a new install starts with every extension.
    internal static void InstallBundled()
    {
        Packages.ForgetRemovedBefore(Directory.GetCreationTimeUtc(AppFolders.Here.State));
        Packages.InstallBundled(Path.Combine(AppContext.BaseDirectory, BundledFolderName));
    }

    // Registers the player services and loads every installed extension. Extensions register their own requests, views
    // and menu items.
    internal static void LoadInstalled()
    {
        // Copying and checking the files needs nothing from the services, so it goes on while they are registered.
        var preparing = Task.Run(Packages.Start);
        PlayerHostServices.Register();
        CoreServices.Register();
        foreach (var (id, prepared) in preparing.GetAwaiter().GetResult())
        {
            var loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var extension = prepared is null ? null : Start(id, prepared);
            PerfLog.Measure($"extension {id} load", loadStarted);
            // Extensions raise player events (for example player.seek) that the player must act on.
            if (extension != null) extension.Host.Raised += ExtensionRegistry.RaiseEvent;
            ExtensionRegistry.Set(id, extension);
            AppLog.Append(LoadLogFile, $"Extension '{id}' loaded={extension != null} sidebar={extension?.Host.Handles(PlayerEvents.SidebarCapability) ?? false}");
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
