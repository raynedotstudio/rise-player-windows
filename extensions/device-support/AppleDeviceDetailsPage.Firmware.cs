using System;
using System.IO;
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
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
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
        await dialog.ShowAsync();
    }
}
