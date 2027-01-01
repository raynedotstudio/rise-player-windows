using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Which Rust core the app runs on, and its updates.</summary>
public sealed partial class CoreCards : UserControl
{
    private enum Stage { Known, Checking, Latest, Unreachable, Available, Installing, NotInstalled }

    private Stage stage;
    private CoreRelease? release;
    private bool hasLooked;

    public CoreCards()
    {
        InitializeComponent();
        Show(Stage.Known);
    }

    /// <summary>Looks for an update when the page is first shown, if the app may look for updates by itself.</summary>
    internal async void Refresh()
    {
        if (hasLooked || !PlayerSettingsStore.Instance.IsOn(SettingKey.AppCheckForUpdates) || !RiseNetwork.IsOnline) return;
        await CheckAsync();
        // Nobody asked, so there is nobody to tell.
        if (stage == Stage.Unreachable) Show(Stage.Known);
    }

    private static bool NeedsRestart => RiseCoreFiles.Next != RiseCoreFiles.Running;

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (NeedsRestart) await ErrorDialog.Guard(XamlRoot, RestartAsync);
        else if (release is not null) await InstallAsync(release);
        else await CheckAsync();
    }

    private async Task CheckAsync()
    {
        hasLooked = true;
        Show(Stage.Checking);
        try
        {
            release = await StreamingShell.Client.NewerCoreAsync();
            Show(release is null ? Stage.Latest : Stage.Available);
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Core update check: {ex.Message}");
            Show(Stage.Unreachable);
        }
    }

    private async Task InstallAsync(CoreRelease newer)
    {
        Show(Stage.Installing);
        try
        {
            await StreamingShell.Client.InstallCoreAsync(newer);
            Show(Stage.Known);
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Core {newer.Version}: {ex.Message}");
            Show(Stage.NotInstalled);
        }
    }

    private static async Task RestartAsync()
    {
        if (await ContentHubView.ConfirmLeaveDeviceAsync()) Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
    }

    private async void OnUseBuiltInClick(object sender, RoutedEventArgs e) => await ErrorDialog.Guard(XamlRoot, () =>
    {
        RiseCoreFiles.UseBuiltIn();
        release = null;
        Show(Stage.Known);
        return Task.CompletedTask;
    });

    private void Show(Stage now)
    {
        stage = now;
        var isWorking = now is Stage.Checking or Stage.Installing;
        Working.IsActive = isWorking;
        Working.Visibility = isWorking.ToVisibility();
        ActionButton.IsEnabled = !isWorking;
        ActionButton.Content = Strings.Get(
            NeedsRestart ? "Settings_Language_RestartButton.Content"
            : release is not null ? "Settings_Core_Update"
            : "Settings_CheckForUpdates.Header");
        CoreCard.Description = Words(now);
        BuiltInCard.Description = Strings.Format("Settings_Core_Version", RiseVersions.Shown(RiseCoreFiles.BuiltIn));
        BuiltInCard.Visibility = (RiseCoreFiles.Running != RiseCoreFiles.BuiltIn && !NeedsRestart && !isWorking).ToVisibility();
        if (hasLooked) FrameworkElementAutomationPeer.FromElement(CoreCard)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private string Words(Stage now)
    {
        if (NeedsRestart) return Strings.Format("Settings_Core_Restart", RiseVersions.Shown(RiseCoreFiles.Next));
        if (now == Stage.Installing) return Strings.Format("Settings_Core_Installing", RiseVersions.Shown(release!.Version));
        var version = Strings.Format("Settings_Core_Version", RiseVersions.Shown(RiseCoreFiles.Running));
        var more = now switch
        {
            Stage.Checking => Strings.Get("Settings_Core_Checking"),
            Stage.Latest => Strings.Get("Settings_Core_Latest"),
            Stage.Unreachable => Strings.Get("Settings_Core_Unreachable"),
            Stage.Available => Strings.Format("Settings_Core_Available", RiseVersions.Shown(release!.Version)),
            Stage.NotInstalled => Strings.Get("Settings_Core_NotInstalled"),
            _ => RiseCoreFiles.Failed is { } failed ? Strings.Format("Settings_Core_Failed", RiseVersions.Shown(failed)) : "",
        };
        return more.Length > 0 ? $"{version} · {more}" : version;
    }
}
