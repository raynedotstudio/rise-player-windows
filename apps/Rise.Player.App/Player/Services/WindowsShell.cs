using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Shell integration for a media file: Explorer, default app, Windows properties, and artwork import/export.
internal sealed class WindowsMediaPropertyStorage(IntPtr owner)
{
    private const uint AssocFriendlyAppName = 4;
    private const uint SeeMaskInvokeIdList = 0x0000000C;
    private const int ShowNormal = 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo lpExecInfo);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern uint AssocQueryString(uint flags, uint str, string pszAssoc, string? pszExtra,
        StringBuilder? pszOut, ref uint pcchOut);

    public async Task<byte[]?> PickArtworkAsync()
    {
        var picker = WindowPickers.FileOpen(owner, PickerLocationId.PicturesLibrary);
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp" }) picker.FileTypeFilter.Add(extension);
        var picked = await picker.PickSingleFileAsync();
        return picked == null ? null : await File.ReadAllBytesAsync(picked.Path);
    }

    public async Task ExportArtworkAsync(byte[] artwork, string suggestedName)
    {
        var picker = WindowPickers.FileSave(owner, PickerLocationId.PicturesLibrary, suggestedName);
        picker.FileTypeChoices.Add(Strings.Get("Picker_Png.Text"), new List<string> { ".png" });
        picker.FileTypeChoices.Add(Strings.Get("Picker_Jpeg.Text"), new List<string> { ".jpg" });
        var target = await picker.PickSaveFileAsync();
        if (target != null)
            await File.WriteAllBytesAsync(target.Path, artwork);
    }

    public async Task<string?> PickSaveDestinationAsync(string suggestedName, string extension, string fileTypeLabel)
    {
        var picker = WindowPickers.FileSave(owner, PickerLocationId.VideosLibrary, suggestedName);
        picker.FileTypeChoices.Add(fileTypeLabel, new List<string> { extension });
        var target = await picker.PickSaveFileAsync();
        return target?.Path;
    }

    public string GetDefaultAppName(string extensionOrPath) => DefaultAppName(extensionOrPath);

    internal static string DefaultAppName(string extensionOrPath)
    {
        var ext = Path.GetExtension(extensionOrPath);
        if (string.IsNullOrWhiteSpace(ext)) return Strings.Get("Picker_Unknown_App.Text");
        uint length = 0;
        AssocQueryString(0, AssocFriendlyAppName, ext, null, null, ref length);
        if (length == 0) return Strings.Get("Picker_Unknown_App.Text");
        var name = new StringBuilder((int)length);
        var hr = AssocQueryString(0, AssocFriendlyAppName, ext, null, name, ref length);
        return hr == 0 && name.Length > 0 ? name.ToString() : Strings.Get("Picker_Unknown_App.Text");
    }

    public void OpenFileLocation(string path) => StartIfExists(path, () =>
        new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    public void OpenFile(string path) => StartIfExists(path, () =>
        new ProcessStartInfo(path) { UseShellExecute = true });

    public void OpenWindowsProperties(string path)
    {
        if (!File.Exists(path)) return;
        var info = new ShellExecuteInfo
        {
            cbSize = Marshal.SizeOf<ShellExecuteInfo>(),
            fMask = SeeMaskInvokeIdList,
            hwnd = owner,
            lpVerb = "properties",
            lpFile = path,
            nShow = ShowNormal
        };
        ShellExecuteEx(ref info);
    }

    public void OpenWithDialog(string path) => StartIfExists(path, () =>
        new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{path}\"") { UseShellExecute = true });

    private static void StartIfExists(string path, Func<ProcessStartInfo> start)
    {
        if (!File.Exists(path)) return;
        try
        {
            Process.Start(start());
        }
        catch (Exception ex)
        {
            _ = ErrorDialog.ShowAsync(null, ex);
        }
    }

}
