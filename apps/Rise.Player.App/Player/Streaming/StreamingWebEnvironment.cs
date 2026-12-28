using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Rise.App.Player;

/// <summary>
/// The browser of the sign-in dialog. It shares its folder with the services' players, which the shared core runs, so a
/// session signed in to in the dialog is the one they play with. WebView2 refuses a second browser with other options on
/// the same folder, so both have the core's.
/// </summary>
internal static class StreamingWebEnvironment
{
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "StreamingWebView");

    private static Task<CoreWebView2Environment>? environment;

    /// <summary>Creates the environment on first use. Call from the UI thread.</summary>
    internal static Task<CoreWebView2Environment> GetAsync() => environment ??= CreateAsync();

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        try
        {
            Directory.CreateDirectory(UserDataFolder);
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = StreamingClient.BrowserArguments };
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
