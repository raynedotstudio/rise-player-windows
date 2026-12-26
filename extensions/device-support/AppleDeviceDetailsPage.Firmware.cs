using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace Rise.DeviceSupport;

// The update and restore commands. Holding Shift picks a firmware file instead of the latest one, as in iTunes.
internal sealed partial class AppleDeviceDetailsPage
{
    private async Task OnCheckUpdatesClickAsync()
    {
        if (IsShiftPressed())
        {
            var ipsw = await PickIpswFileAsync();
            if (ipsw is null) return;

            var ok = await ConfirmAsync(
                "Update Device",
                $"Update {viewModel.DeviceName} using \"{Path.GetFileName(ipsw)}\"? Your data and settings will be preserved.",
                "Update");
            if (ok)
                await viewModel.RunFirmwareAsync(ipsw, eraseRestore: false);
            return;
        }

        if (!viewModel.IsIosDevice)
        {
            var versionSuffix = string.IsNullOrWhiteSpace(viewModel.CurrentSoftwareVersion)
                ? string.Empty
                : $" ({viewModel.CurrentSoftwareVersion})";
            await ShowMessageAsync(
                "Software is Up to Date",
                $"{viewModel.DeviceName} is running the latest software version{versionSuffix}.");
            return;
        }

        if (string.IsNullOrWhiteSpace(viewModel.ProductType))
        {
            await ShowMessageAsync("Check for Updates", "Could not read the device's model identifier (ProductType).");
            return;
        }

        var info = await viewModel.CheckForUpdatesAsync();
        if (info is null) return;

        if (!info.IsUpdateAvailable)
        {
            var current = string.IsNullOrWhiteSpace(viewModel.CurrentSoftwareVersion) ? info.LatestVersion : viewModel.CurrentSoftwareVersion;
            await ShowMessageAsync("Software is Up to Date", $"{viewModel.DeviceName} is running the latest signed version ({current}).");
            return;
        }

        var sizeText = info.FileSizeBytes > 0 ? $" ({info.FileSizeBytes / (1024.0 * 1024.0 * 1024.0):F2} GB)" : string.Empty;
        var download = await ConfirmAsync(
            "Software Update Available",
            $"Version {info.LatestVersion} (build {info.BuildId}){sizeText} is available for {viewModel.DeviceName}. Download and update now?",
            "Download and Update");
        if (download)
            await viewModel.DownloadAndUpdateAsync(info);
    }

    private async Task OnRestoreClickAsync()
    {
        if (IsShiftPressed())
        {
            var ipsw = await PickIpswFileAsync();
            if (ipsw is null) return;

            var ok = await ConfirmAsync(
                "Restore Device",
                $"Restore {viewModel.DeviceName} using \"{Path.GetFileName(ipsw)}\"? All media and data on this device will be erased.",
                "Restore");
            if (ok)
                await viewModel.RunFirmwareAsync(ipsw, eraseRestore: true);
            return;
        }

        var confirmed = await ConfirmAsync(
            "Restore Device",
            $"Are you sure you want to restore {viewModel.DeviceName} to the latest signed firmware? All media and data will be erased.",
            "Restore");
        if (confirmed)
            await viewModel.RunFirmwareAsync(ipswPath: null, eraseRestore: true);
    }

    private Task<bool>? leaveQuestion;

    /// <summary>The device this page is updating or restoring, or null when it is not.</summary>
    internal string? UpdatingDeviceId => viewModel.IsFirmwareBusy ? viewModel.DeviceId : null;

    /// <summary>
    /// Whether this page may be left. Leaving stops a firmware update or restore, so the user is warned first, and one
    /// they agree to stop has ended by the time this answers.
    /// </summary>
    internal Task<bool> ConfirmLeaveAsync()
    {
        if (!viewModel.IsFirmwareBusy) return Task.FromResult(true);
        // Navigating away and closing the window can both ask while the question is open. Both get its answer.
        if (leaveQuestion is not { IsCompleted: false }) leaveQuestion = AskToLeaveAsync();
        return leaveQuestion;
    }

    private async Task<bool> AskToLeaveAsync()
    {
        if (XamlRoot is null) return false;
        var restoring = viewModel.IsRestoreRunning;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ResourceStrings.Get(restoring ? "AppleDevice_Leave_RestoreTitle" : "AppleDevice_Leave_DownloadTitle"),
            Content = ResourceStrings.Format(restoring ? "AppleDevice_Leave_RestoreBodyFormat" : "AppleDevice_Leave_DownloadBodyFormat", viewModel.DeviceName),
            PrimaryButtonText = ResourceStrings.Get("AppleDevice_Leave_Stop"),
            CloseButtonText = ResourceStrings.Get(restoring ? "AppleDevice_Leave_KeepRestoring" : "AppleDevice_Leave_KeepDownloading"),
            DefaultButton = ContentDialogButton.Close,
        };

        // The question answers itself if the update finishes first, and is asked again if a download turns into a restore.
        void OnStateChanged(object? sender, EventArgs args)
        {
            if (!viewModel.IsFirmwareBusy || viewModel.IsRestoreRunning != restoring) dialog.Hide();
        }

        viewModel.StateChanged += OnStateChanged;
        try
        {
            var stop = await dialog.ShowInAppThemeAsync() == ContentDialogResult.Primary;
            if (!viewModel.IsFirmwareBusy) return true;
            if (viewModel.IsRestoreRunning != restoring) return await AskToLeaveAsync();
            if (!stop) return false;
        }
        catch (COMException)
        {
            // Another dialog is already open; the update carries on.
            return false;
        }
        finally
        {
            viewModel.StateChanged -= OnStateChanged;
        }
        await viewModel.StopFirmwareAsync();
        return true;
    }

    private static bool IsShiftPressed() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

    private async Task<string?> PickIpswFileAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            FileTypeFilter = { ".ipsw" },
        };
        if (!WindowPickers.Initialize(picker, XamlRoot)) return null;
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primaryButtonText)
    {
        if (XamlRoot is null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = ResourceStrings.Get("AppleDevice_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowInAppThemeAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        if (XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        };
        await dialog.ShowInAppThemeAsync();
    }
}
