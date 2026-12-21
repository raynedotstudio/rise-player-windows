using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Rise.DeviceSupport;

// A folder on the way from the app's Documents folder to the one shown, for the breadcrumb.
internal sealed record AppleAppFolder(string Name, string Path);

// A row of the file list.
internal sealed record AppleAppFileItem(AppleAppFileEntry Entry)
{
    public string Name => Entry.Name;
    public string Glyph => Entry.IsFolder ? "\uE8B7" : "\uE8A5";
    public string SizeText => Entry.IsFolder ? string.Empty : MediaDeviceClassifier.FormatBytes((ulong)Entry.Size);
    public string ModifiedText => Entry.Modified?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;
}

// Browses an app's shared Documents folder as iTunes File Sharing does: open folders, save items to the PC, add files
// and delete items. Device work runs off the UI thread, one operation at a time, over a session opened on first use.
internal sealed partial class AppleAppFilesViewModel : ObservableObject, IDisposable
{
    private readonly string? udid;
    private readonly DeviceHostBridge bridge;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource disposeCts = new();
    private LibimobiledeviceBridge.AppDocuments? session;

    public AppleAppFilesViewModel(string? udid, AppleDeviceAppItem app, DeviceHostBridge bridge)
    {
        this.udid = udid;
        this.bridge = bridge;
        App = app;
        Folders.Add(new AppleAppFolder(app.Name, LibimobiledeviceBridge.AppDocuments.RootPath));
    }

    public AppleDeviceAppItem App { get; }

    public ObservableCollection<AppleAppFolder> Folders { get; } = new();

    [ObservableProperty]
    public partial IReadOnlyList<AppleAppFileItem> Items { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    // Set when the device would not open the app's folder, for example because it is locked.
    [ObservableProperty]
    public partial bool IsUnavailable { get; private set; }

    private string CurrentFolder => Folders[^1].Path;

    public Task RefreshAsync() => ListAsync(CurrentFolder);

    public async Task OpenFolderAsync(AppleAppFileItem folder)
    {
        if (!folder.Entry.IsFolder || IsBusy) return;
        Folders.Add(new AppleAppFolder(folder.Name, folder.Entry.Path));
        await RefreshAsync();
    }

    // Goes back to a folder shown in the breadcrumb, 0 being the app's Documents folder.
    public async Task GoToFolderAsync(int index)
    {
        if (index < 0 || index >= Folders.Count || IsBusy) return;
        while (Folders.Count > index + 1)
            Folders.RemoveAt(Folders.Count - 1);
        await RefreshAsync();
    }

    public async Task SaveAsync(IReadOnlyList<AppleAppFileItem> items, string localFolder)
    {
        if (items.Count == 0) return;
        var saved = await RunAsync(ResourceStrings.Get("AppleDevice_Files_Saving"), (documents, token) =>
        {
            foreach (var item in items)
                documents.Download(item.Entry, localFolder, token);
        });
        if (saved)
            await bridge.ShowNoticeAsync(ResourceStrings.Format("AppleDevice_Files_SavedFormat", items.Count, localFolder), "\uE74E");
    }

    public async Task AddAsync(IReadOnlyList<string> localPaths)
    {
        if (localPaths.Count == 0) return;
        var folder = CurrentFolder;
        var added = await RunAsync(ResourceStrings.Get("AppleDevice_Files_Adding"), (documents, token) =>
        {
            foreach (var path in localPaths)
                documents.Upload(path, folder, token);
        });
        if (added)
            await bridge.ShowNoticeAsync(ResourceStrings.Format("AppleDevice_Files_AddedFormat", localPaths.Count, App.Name), "\uE710");
        await RefreshAsync();
    }

    public async Task DeleteAsync(IReadOnlyList<AppleAppFileItem> items)
    {
        if (items.Count == 0) return;
        await RunAsync(ResourceStrings.Get("AppleDevice_Files_Deleting"), (documents, _) =>
        {
            foreach (var item in items)
                documents.Delete(item.Entry);
        });
        await RefreshAsync();
    }

    private async Task ListAsync(string folder)
    {
        IReadOnlyList<AppleAppFileEntry> entries = [];
        if (await RunAsync(string.Empty, (documents, _) => entries = documents.List(folder)))
            Items = entries.Select(entry => new AppleAppFileItem(entry)).ToList();
    }

    // Runs device work on a background thread. Failures are reported to the user, and return false.
    private async Task<bool> RunAsync(string status, Action<LibimobiledeviceBridge.AppDocuments, CancellationToken> work)
    {
        var token = disposeCts.Token;
        try
        {
            await gate.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        IsBusy = true;
        StatusText = status;
        try
        {
            await Task.Run(() =>
            {
                session ??= LibimobiledeviceBridge.OpenAppDocuments(udid, App.BundleId);
                if (session is null) throw new UnauthorizedAccessException();
                work(session, token);
            }, token);
            IsUnavailable = false;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            IsUnavailable = true;
            return false;
        }
        catch (Exception ex)
        {
            await bridge.ShowNoticeAsync(ex.Message, "\uE783");
            return false;
        }
        finally
        {
            IsBusy = false;
            StatusText = string.Empty;
            gate.Release();
        }
    }

    // Stops queued work and closes the connection once the operation in progress has finished.
    public void Dispose()
    {
        disposeCts.Cancel();
        _ = Task.Run(async () =>
        {
            await gate.WaitAsync();
            session?.Dispose();
            session = null;
        });
    }
}
