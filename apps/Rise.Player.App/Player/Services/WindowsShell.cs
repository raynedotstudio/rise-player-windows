using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

// Shell integration for a media file: Explorer, default app, Windows properties, and artwork import/export.
internal sealed class WindowsMediaPropertyStorage(IntPtr owner)
{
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

    internal static string DefaultAppName(string extensionOrPath) =>
        RiseDesktop.DefaultApp(extensionOrPath) ?? Strings.Get("Picker_Unknown_App.Text");

    public void OpenFileLocation(string path)
    {
        if (File.Exists(path)) Try(() => RiseDesktop.Reveal(path));
    }

    public void OpenFile(string path) => Try(() => RiseDesktop.OpenFile(path));

    public void OpenWindowsProperties(string path)
    {
        // Windows shows its own message when this does not work.
        try { RiseDesktop.ShowProperties(path, owner); }
        catch (RiseCoreException ex) { Debug.WriteLine(ex); }
    }

    public void OpenWithDialog(string path) => Try(() => RiseDesktop.OpenWith(path));

    private static void Try(Action open)
    {
        try
        {
            open();
        }
        catch (Exception ex)
        {
            _ = ErrorDialog.ShowAsync(null, ex);
        }
    }
}
