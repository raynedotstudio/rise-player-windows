using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Rise.App.Player.Services;

// Shares local files or text through the Windows share sheet; falls back to copying the content to the clipboard.
internal static class ShareService
{
    // Only files that exist are shared. Titles fall back to the first file name when none is given.
    public static async Task ShareFilesAsync(IntPtr owner, IReadOnlyList<string> paths, string title)
    {
        var existing = paths.Where(File.Exists).ToList();
        if (existing.Count == 0) return;
        try
        {
            var files = new List<StorageFile>(existing.Count);
            foreach (var path in existing) files.Add(await StorageFile.GetFileFromPathAsync(path));
            ShowShareUi(owner, string.IsNullOrEmpty(title) ? files[0].Name : title, data => data.SetStorageItems(files));
        }
        catch (Exception ex)
        {
            AppLog.Append("share.log", $"Share sheet unavailable, copying paths instead: {ex}");
            await CopyTextAsync(string.Join(Environment.NewLine, existing));
        }
    }

    public static async Task ShareTextAsync(IntPtr owner, string text, string title)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            ShowShareUi(owner, title, data => data.SetText(text));
        }
        catch (Exception ex)
        {
            AppLog.Append("share.log", $"Share sheet unavailable, copying text instead: {ex}");
            await CopyTextAsync(text);
        }
    }

    private static void ShowShareUi(IntPtr owner, string title, Action<DataPackage> fill)
    {
        DataTransferManagerInterop.ShowShareUi(owner, dtm =>
        {
            void Handler(DataTransferManager sender, DataRequestedEventArgs args)
            {
                sender.DataRequested -= Handler;
                args.Request.Data.Properties.Title = title;
                fill(args.Request.Data);
            }
            dtm.DataRequested += Handler;
        });
    }

    // False after a failure, which is shown.
    internal static async Task<bool> CopyTextAsync(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Append("share.log", $"Clipboard copy failed: {ex}");
            await ErrorDialog.ShowAsync(null, ex);
            return false;
        }
    }
}
