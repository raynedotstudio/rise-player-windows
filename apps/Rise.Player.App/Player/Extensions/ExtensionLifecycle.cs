using System;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player.Extensions;

// Keeps the optional providers and the shell context menu in step with what is installed on disk.
internal static class ExtensionLifecycle
{
    // Reloads every installed extension off the UI thread, then runs onLoaded on the UI thread.
    internal static void ReloadProvidersInBackground(IUiDispatcher dispatcher, Action onLoaded)
    {
        _ = Task.Run(() =>
        {
            ExtensionStore.LoadInstalled();
            dispatcher.Enqueue(onLoaded);
        });
    }

    // Clears the in-memory provider held for an extension that was just removed.
    internal static void ReleaseProvider(string extensionId)
    {
        ExtensionMenuRegistry.RemoveExtension(extensionId);
        ExtensionRegistry.Set(extensionId, null);
    }

    internal static void RefreshShellMenuInBackground()
    {
        _ = Task.Run(() =>
        {
            try { FileMenu.Register(); }
            catch (Exception ex) { ExtensionLoader.ReportFailure(ex); }
        });
    }
}
