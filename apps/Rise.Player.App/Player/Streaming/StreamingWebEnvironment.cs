using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// The one WebView2 browser profile shared by streaming sign-in and the Apple Music player, so a session signed in
/// through the sign-in dialog is the session the player plays with. Every WebView2 using this folder must be created
/// from this environment, because WebView2 refuses a second environment with different options on the same folder.
/// </summary>
internal static class StreamingWebEnvironment
{
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "StreamingWebView");

    // Songs start from the app, not from a click inside the page, and Windows media keys stay with the app.
    // The services' scripts run for as long as songs play, so the browser favours a small footprint over script speed.
    // It also runs fewer processes: no spare page waiting to be used, and network and audio inside the main process.
    private const string BrowserArguments =
        "--autoplay-policy=no-user-gesture-required --js-flags=--optimize-for-size --disable-extensions " +
        "--disable-features=HardwareMediaKeyHandling,SpareRendererForSitePerProcess,AudioServiceOutOfProcess " +
        "--enable-features=NetworkServiceInProcess2";

    private static Task<CoreWebView2Environment>? environment;

    /// <summary>Creates the environment on first use. Call from the UI thread.</summary>
    internal static Task<CoreWebView2Environment> GetAsync() => environment ??= CreateAsync();

    private static void ListProcesses(CoreWebView2Environment browser)
    {
        var ids = new List<int>();
        foreach (var process in browser.GetProcessInfos()) ids.Add(process.ProcessId);
        IdleMemory.BrowserProcesses = () => ids;
    }

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        try
        {
            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = BrowserArguments };
            var created = await CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, UserDataFolder, options);
            // Kept up to date here, as the environment can only be asked on this thread.
            created.ProcessInfosChanged += (_, _) => ListProcesses(created);
            ListProcesses(created);
            return created;
        }
        catch
        {
            // A failed start (for example the WebView2 runtime is missing) can be retried later.
            environment = null;
            throw;
        }
    }
}
