using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Rise.App;

namespace Rise.App.Player.Services;

// Drives the --self-test launch flag: runs the settings UI self-test and logs results to self-test.log.
internal static class SettingsSelfTest
{
    private const string LogFileName = "self-test.log";

    public static async Task RunAsync(ShellWindow shellWindow)
    {
        var logPath = Path.Combine(AppFolders.Here.State, LogFileName);
        void Log(string msg)
        {
            try { File.AppendAllText(logPath, msg + "\n"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        try { File.WriteAllText(logPath, "SelfTest start\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        Application.Current.UnhandledException += (_, e) => Log($"FAIL: UI UnhandledException: {e.Exception}");
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is Microsoft.UI.Xaml.Markup.XamlParseException or NotImplementedException)
                Log($"FirstChance {e.Exception.GetType().Name}: {e.Exception.Message}");
        };

        await Task.Delay(1200);
        try { shellWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 420)); }
        catch (InvalidOperationException) { }
        try
        {
            var settingsWindow = new SettingsWindow(_ => shellWindow.ViewModel, _ => { });
            settingsWindow.Activate();
            await settingsWindow.RunSettingsSelfTestAsync(Log);
            settingsWindow.Close();
        }
        catch (Exception ex)
        {
            Log($"FAIL: SettingsWindow self-test -> {ex}");
        }

        Log("SelfTest complete");
        await Task.Delay(300);
        Environment.Exit(0);
    }
}
