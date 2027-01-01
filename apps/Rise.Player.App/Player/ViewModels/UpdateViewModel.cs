using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.App.Player;
using Rise.Library.Native;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel;

namespace Rise.App.Player.ViewModels;

public sealed class ExtensionUpdateItem
{
    internal ExtensionUpdateItem(CatalogEntry entry)
    {
        Entry = entry;
        Name = entry.Name;
        VersionText = Strings.Format("Ui_Update_Version.Text", RiseVersions.Shown(entry.Version));
    }

    internal CatalogEntry Entry { get; }
    public string Name { get; }
    public string VersionText { get; }
}

/// <summary>Owns the startup update checks and the pending extension update list.</summary>
internal sealed partial class UpdateViewModel : ObservableObject
{
    private readonly PlayerViewModel player;
    private readonly List<ExtensionUpdateItem> pendingUpdates = new();
    private bool checkStarted;
    private bool installing;

    public UpdateViewModel(PlayerViewModel player)
    {
        this.player = player;
    }

    public IReadOnlyList<ExtensionUpdateItem> PendingUpdates => pendingUpdates;

    public string? AppUpdateUrl { get; private set; }

    public string? AppUpdateVersion { get; private set; }

    public event EventHandler? AppUpdateAvailable;

    public event EventHandler? ExtensionUpdatesAvailable;

    public event EventHandler? ExtensionUpdatesCleared;

    /// <summary>Starts the update checks once per session.</summary>
    public void Start()
    {
        if (checkStarted) return;
        checkStarted = true;
        if (!RiseNetwork.IsOnline) return;
        _ = CheckForAppUpdateAsync();
        _ = CheckForExtensionUpdatesAsync();
    }

    private async Task CheckForAppUpdateAsync()
    {
        AppRelease? release;
        try
        {
            var running = Package.Current.Id.Version;
            release = await StreamingShell.Client.NewerReleaseAsync(new Version(running.Major, running.Minor, running.Build, running.Revision));
        }
        catch (InvalidOperationException)
        {
            // Not packaged, so there is no version to compare.
            return;
        }
        if (release is null) return;
        AppUpdateUrl = release.PageUrl;
        AppUpdateVersion = RiseVersions.Shown(release.Version);
        AppUpdateAvailable?.Invoke(this, EventArgs.Empty);
    }

    private async Task CheckForExtensionUpdatesAsync()
    {
        try
        {
            var updates = await ExtensionStore.Packages.NewerAsync(StreamingShell.Client, withMissing: false);
            if (updates.Length == 0) return;
            pendingUpdates.Clear();
            pendingUpdates.AddRange(updates.Select(entry => new ExtensionUpdateItem(entry)));
            ExtensionUpdatesAvailable?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // Update checks are best effort; a network failure should not affect startup.
        }
    }

    /// <summary>Installs every pending update. Returns false if an install is already running.</summary>
    public async Task<bool> UpdateAllAsync()
    {
        if (!BeginInstall()) return false;
        try
        {
            foreach (var item in pendingUpdates.ToList())
                await InstallAsync(item);
        }
        finally
        {
            installing = false;
        }
        return true;
    }

    /// <summary>Installs a single pending update. Returns false if an install is already running.</summary>
    public async Task<bool> UpdateOneAsync(ExtensionUpdateItem item)
    {
        if (!BeginInstall()) return false;
        try
        {
            await InstallAsync(item);
        }
        finally
        {
            installing = false;
        }
        return true;
    }

    private bool BeginInstall()
    {
        if (installing) return false;
        installing = true;
        return true;
    }

    private async Task InstallAsync(ExtensionUpdateItem item)
    {
        if (!await player.InstallFromCatalogAsync(item.Entry)) return;
        pendingUpdates.Remove(item);
        if (pendingUpdates.Count == 0) ExtensionUpdatesCleared?.Invoke(this, EventArgs.Empty);
    }
}
