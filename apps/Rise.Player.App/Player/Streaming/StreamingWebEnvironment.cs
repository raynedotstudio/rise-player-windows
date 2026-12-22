using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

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
    private const string BrowserArguments =
        "--autoplay-policy=no-user-gesture-required --disable-features=HardwareMediaKeyHandling --js-flags=--optimize-for-size";

    private static Task<CoreWebView2Environment>? environment;

    /// <summary>Creates the environment on first use. Call from the UI thread.</summary>
    internal static Task<CoreWebView2Environment> GetAsync() => environment ??= CreateAsync();

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        try
        {
            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = BrowserArguments };
            return await CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, UserDataFolder, options);
        }
        catch
        {
            // A failed start (for example the WebView2 runtime is missing) can be retried later.
            environment = null;
            throw;
        }
    }
}
