using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed class WindowsFilePicker(IntPtr owner) : IFilePicker
{
    public Task<IReadOnlyList<string>> PickAsync() =>
        OpenAsync(MediaFormats.Extensions, multiple: true, PickerLocationId.ComputerFolder);

    public Task<IReadOnlyList<string>> PickFilesAsync(IReadOnlyList<string> extensions) =>
        OpenAsync(extensions, multiple: false, PickerLocationId.ComputerFolder);

    public Task<IReadOnlyList<string>> PickMultipleFilesAsync(IReadOnlyList<string> extensions) =>
        OpenAsync(extensions, multiple: true, PickerLocationId.DocumentsLibrary);

    private async Task<IReadOnlyList<string>> OpenAsync(IEnumerable<string> extensions, bool multiple, PickerLocationId location)
    {
        var picker = WindowPickers.FileOpen(owner, location);
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        if (multiple)
        {
            var files = await picker.PickMultipleFilesAsync();
            return files.Select(file => file.Path).ToArray();
        }
        var file = await picker.PickSingleFileAsync();
        return file == null ? Array.Empty<string>() : new[] { file.Path };
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName, IReadOnlyDictionary<string, IReadOnlyList<string>> choices)
    {
        var picker = WindowPickers.FileSave(owner, PickerLocationId.PicturesLibrary, suggestedName);
        foreach (var choice in choices) picker.FileTypeChoices.Add(choice.Key, choice.Value.ToList());
        var target = await picker.PickSaveFileAsync();
        return target?.Path;
    }
}

internal sealed class WindowsClipboardImage : IClipboardImage
{
    public Task SetImageFromFileAsync(string path) => Task.Run(() => Rise.Library.Native.RiseDesktop.CopyPicture(path));
}

internal sealed class WindowsFolderPicker(IntPtr owner) : IFolderPicker
{
    public async Task<IReadOnlyList<string>> PickAsync()
    {
        var picker = WindowPickers.Folder(owner, PickerLocationId.MusicLibrary);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return Array.Empty<string>();
        return await MediaFormats.ReadFolderAsync(folder.Path);
    }

    public async Task<string?> PickFolderPathAsync()
    {
        var picker = WindowPickers.Folder(owner, PickerLocationId.MusicLibrary);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}

internal sealed class UiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public void Enqueue(Action action)
    {
        if (!queue.TryEnqueue(() => Run(action)))
            System.Diagnostics.Debug.WriteLine("The player window closed before a playback notification could be displayed.");
    }

    // What is thrown here ends the app without App.UnhandledException being told, so this is the only word of why.
    private static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            AppLog.Append(App.CrashLogFile, $"{ex}\n");
            throw;
        }
    }
}
