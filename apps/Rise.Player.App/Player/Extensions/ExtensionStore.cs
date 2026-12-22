using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage.Pickers;

namespace Rise.App.Player.Extensions;

// Installs .rmpx packages into %LOCALAPPDATA%\Rise Media Player\Extensions\<id>\ and loads them at startup.
internal static class ExtensionStore
{
    internal const int HostApiVersion = 2;
    internal const string ManifestName = "manifest.json";
    internal const string IconName = "icon.png";
    internal const string BundledFolderName = "BundledExtensions";
    private const string LoadLogFile = "extensions.log";

    private static readonly string RootFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rise Media Player", "Extensions");

    private static readonly string IconCacheFolder = Path.Combine(RootFolder, ".icons");

    internal static string InstallFolderFor(string id) => Path.Combine(RootFolder, id);

    // Extension data lives beside the install folders, never in them: an install folder holds only
    // signed files (it is verified before every load), and data now survives updates.
    private static readonly string DataRoot = Path.Combine(Path.GetDirectoryName(RootFolder)!, "ExtensionData");

    internal static string DataFolderFor(string id) => Path.Combine(DataRoot, id);

    // Builds before this kept data in <install>\data. Moves it out once; if data already exists in the new
    // place, the old copy is kept beside it rather than merged or deleted.
    private static void MigrateDataFolder(string id)
    {
        var legacy = Path.Combine(InstallFolderFor(id), "data");
        if (!Directory.Exists(legacy)) return;
        try
        {
            Directory.CreateDirectory(DataRoot);
            var target = DataFolderFor(id);
            if (Directory.Exists(target))
                target = Path.Combine(DataRoot, $"{id}.migrated-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.Move(legacy, target);
            AppLog.Append(LoadLogFile, $"Extension '{id}' data moved to {target}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' data could not be moved: {ex.Message}");
        }
    }

    // Returns the PNG icon an installed extension ships, or null if it has none.
    internal static string? InstalledIconPath(string id)
    {
        var path = Path.Combine(InstallFolderFor(id), IconName);
        return File.Exists(path) ? path : null;
    }

    // Copies an installed extension's icon into the icon cache, so the notice can still show it after removal.
    internal static string? CacheInstalledIcon(string id, string version)
    {
        var source = InstalledIconPath(id);
        if (source == null) return null;
        try
        {
            var cached = CachedIconPath(id, version);
            File.Copy(source, cached, overwrite: true);
            return cached;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string CachedIconPath(string id, string version)
    {
        Directory.CreateDirectory(IconCacheFolder);
        return Path.Combine(IconCacheFolder, $"{id}-{version}.png");
    }

    // Extracts a catalogue package's icon into the icon cache. Returns null if the package has no icon.
    private static string? ExtractCatalogIcon(ZipArchive archive, ExtensionManifest manifest)
    {
        var icon = archive.GetEntry(IconName);
        if (icon == null) return null;
        var cached = CachedIconPath(manifest.Id, manifest.Version);
        icon.ExtractToFile(cached, overwrite: true);
        return cached;
    }

    // Installs the bundled .rmpx packages that are missing or older than the shipped version.
    // An extension the user removed stays removed until a newer version ships or the user installs it again.
    internal static Dictionary<string, string> InstalledVersions() =>
        ListInstalled().ToDictionary(m => m.Id, m => m.Version, StringComparer.OrdinalIgnoreCase);

    internal static void InstallBundled()
    {
        var bundledFolder = Path.Combine(AppContext.BaseDirectory, BundledFolderName);
        if (!Directory.Exists(bundledFolder)) return;

        var installed = InstalledVersions();
        foreach (var package in Directory.GetFiles(bundledFolder, "*.rmpx"))
        {
            try
            {
                var bundled = ReadLocalPackage(package);
                if (bundled == null) continue;
                var bundledArch = PackageHasArchLayout(package);
                if (installed.TryGetValue(bundled.Id, out var currentVersion)
                    && !IsNewerVersion(bundled.Version, currentVersion)
                    && InstalledHasArchLayout(bundled.Id) == bundledArch
                    && InstalledIsCurrentContract(bundled.Id)) continue;
                if (File.Exists(RemovedMarkerPath(bundled.Id))
                    && !IsNewerVersion(bundled.Version, File.ReadAllText(RemovedMarkerPath(bundled.Id)).Trim())) continue;
                Install(package);
            }
            catch (Exception ex)
            {
                AppLog.Append(LoadLogFile, $"Bundled extension '{package}' failed to install: {ex}");
            }
        }
    }

    // Runs before the window exists: removes folders marked for removal, registers the player services,
    // and loads every installed extension. Extensions register their own requests, views and menu items.
    internal static void LoadInstalled()
    {
        ProcessPendingRemovals();
        CleanStaleShadowCopies();
        PlayerHostServices.Register();
        // Copying and checking the files takes most of the time and needs nothing from the other extensions, so it is
        // done for all of them at once. They then start one after another, in folder order.
        var prepared = ListInstalled()
            .Select(manifest => (Manifest: manifest, Shadow: NextShadowFolder(manifest.Id)))
            .Select(item => (item.Manifest, Ready: Task.Run(() => PrepareExtension(item.Manifest.Id, item.Shadow))))
            .ToList();
        foreach (var (manifest, ready) in prepared)
        {
            var loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var extension = ready.GetAwaiter().GetResult() is { } files ? StartExtension(manifest.Id, files) : null;
            PerfLog.Measure($"extension {manifest.Id} load", loadStarted);
            // Extensions raise player events (for example player.seek) that the player must act on.
            if (extension != null) extension.Host.Raised += ExtensionRegistry.RaiseEvent;
            ExtensionRegistry.Set(manifest.Id, extension);
            AppLog.Append(LoadLogFile, $"Extension '{manifest.Id}' loaded={extension != null} sidebar={extension?.Host.Handles(PlayerEvents.SidebarCapability) ?? false}");
        }
    }

    // Returns every installed extension's manifest, in folder order.
    internal static List<ExtensionManifest> ListInstalled()
    {
        var result = new List<ExtensionManifest>();
        if (!Directory.Exists(RootFolder)) return result;
        foreach (var folder in Directory.GetDirectories(RootFolder))
        {
            if (folder.Contains(".old-", StringComparison.OrdinalIgnoreCase)) continue;
            var manifestPath = Path.Combine(folder, ManifestName);
            if (!File.Exists(manifestPath)) continue;
            try
            {
                var manifest = ReadManifest(manifestPath);
                if (manifest != null) result.Add(manifest);
            }
            catch
            {
                // Skip folders with a damaged manifest.
            }
        }
        return result;
    }

    // Each run loads from its own copy, so the install folder stays free to be replaced or removed while the app runs.
    private static readonly string ShadowRoot = Path.Combine(RootFolder, ".run", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static readonly Dictionary<string, int> loadCounts = new();

    private static void CleanStaleShadowCopies()
    {
        var runRoot = Path.Combine(RootFolder, ".run");
        if (!Directory.Exists(runRoot)) return;
        foreach (var dir in Directory.GetDirectories(runRoot))
        {
            if (string.Equals(dir, ShadowRoot, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(dir, true); }
            catch { /* Still in use by another running instance. */ }
        }
    }

    // Copies an install folder without the builds for other architectures, which this process can never load.
    private static void CopyForThisProcess(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (!name.Equals("arch", StringComparison.OrdinalIgnoreCase))
            {
                CopyDirectory(dir, Path.Combine(destination, name));
                continue;
            }
            var own = Path.Combine(dir, RiseExtensions.ProcessRid);
            if (Directory.Exists(own)) CopyDirectory(own, Path.Combine(destination, name, RiseExtensions.ProcessRid));
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    // Packages ship one build per architecture under arch\<rid>\; this picks the one for the running process.
    private static string ArchEntry(string folder, CheckedExtensionManifest manifest)
    {
        foreach (var candidate in manifest.EntryCandidates)
            if (File.Exists(Path.Combine(folder, candidate))) return candidate;
        return manifest.Entry;
    }

    private static bool PackageHasArchLayout(string packagePath)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        return zip.Entries.Any(e => e.FullName.StartsWith("arch/", StringComparison.OrdinalIgnoreCase));
    }

    private static bool InstalledHasArchLayout(string id) =>
        Directory.Exists(Path.Combine(InstallFolderFor(id), "arch"));

    // Packages built before the contract rename ship Rise.Extensibility.dll and cannot load on the current host.
    // Native extensions do not use the .NET contract at all.
    private static bool InstalledIsCurrentContract(string id) =>
        ReadManifest(Path.Combine(InstallFolderFor(id), ManifestName)) is { Runtime: "native" }
        || Directory.EnumerateFiles(InstallFolderFor(id), "Rise.Player.Extensions.dll", SearchOption.AllDirectories).Any();

    // Every load gets a fresh shadow folder. Loaded DLLs stay locked for the life of the process,
    // so an updated extension is loaded from new files instead of reusing the old ones.
    private static string NextShadowFolder(string id)
    {
        loadCounts.TryGetValue(id, out var count);
        loadCounts[id] = count + 1;
        return Path.Combine(ShadowRoot, $"{id}-{count}");
    }

    private sealed record PreparedExtension(string Folder, CheckedExtensionManifest Manifest);

    // Copies an installed extension to its shadow folder and checks the copy. Null when it is missing, changed or
    // incompatible. Runs on several threads at once, one per extension.
    private static PreparedExtension? PrepareExtension(string id, string shadow)
    {
        var folder = InstallFolderFor(id);
        var manifestPath = Path.Combine(folder, ManifestName);
        if (!File.Exists(manifestPath)) return null;

        try
        {
            MigrateDataFolder(id);
            if (ReadManifest(manifestPath) is not { ApiVersion: HostApiVersion }) return null;

            CopyForThisProcess(folder, shadow);

            // Check the copy that is actually loaded: its manifest must still be signed and every file in it
            // must match the signed hashes, so files changed after install are never loaded.
            var package = ExtensionSignature.VerifyFolder(shadow);
            var manifest = CheckManifest(package.ManifestBytes);
            return string.Equals(manifest.Id, id, StringComparison.OrdinalIgnoreCase) ? new PreparedExtension(shadow, manifest) : null;
        }
        catch (Exception ex)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' failed its checks\n{ex}\n");
            return null;
        }
    }

    // Loads a prepared extension through its [RiseExtension] entry type, or its native entry point. Null when it fails.
    private static LoadedExtension? StartExtension(string id, PreparedExtension prepared)
    {
        try
        {
            var entry = ArchEntry(prepared.Folder, prepared.Manifest);
            return prepared.Manifest.Runtime == ExtensionRuntime.Native
                ? ExtensionLoader.LoadNative(id, prepared.Folder, entry)
                : ExtensionLoader.Load(id, prepared.Folder, entry);
        }
        catch (Exception ex)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' failed to load\n{ex}\n");
            return null;
        }
    }

    // Validates a .rmpx archive and installs it. Returns the installed manifest, or throws InvalidDataException.
    // The caller loads it afterwards. Reads, verifies and unpacks the whole package, so keep it off the UI thread.
    internal static ExtensionManifest Install(string packagePath)
    {
        using var archive = ZipFile.OpenRead(packagePath);
        // Verify before anything is trusted or extracted: unsigned, tampered or ambiguous packages
        // (duplicate or case-variant entries) never reach the disk. The manifest is read from the verified bytes.
        var package = ExtensionSignature.Verify(archive);
        CheckManifest(package.ManifestBytes);
        var manifest = JsonSerializer.Deserialize(package.ManifestBytes, AppJsonContext.Default.ExtensionManifest)
            ?? throw new InvalidDataException("The manifest is empty.");

        var target = InstallFolderFor(manifest.Id);
        if (File.Exists(RemovedMarkerPath(manifest.Id))) File.Delete(RemovedMarkerPath(manifest.Id));
        // Keep the extension's data when an update replaces its folder.
        MigrateDataFolder(manifest.Id);
        var staging = target + ".installing";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        try
        {
            // Writes the verified manifest and signature, plus only the files the signed manifest lists.
            ExtensionPackage.Extract(archive, package, staging);

            // Old files may be locked by this process. Move the old folder aside (renames work even when
            // files inside are loaded), then put the new version in place. The old copy is removed at next start.
            if (Directory.Exists(target))
            {
                var retired = target + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(target, retired);
                try { Directory.Delete(retired, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Directory.Move(staging, target);
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }

        return manifest;
    }

    // Removes an installed extension. If its DLLs are still loaded in this process, the folder is
    // marked for removal and deleted on the next start. Returns true if the extension was found.
    internal static RemoveResult Uninstall(string id)
    {
        var folder = InstallFolderFor(id);
        if (!Directory.Exists(folder)) return RemoveResult.NotFound;

        // Record the removed version so bundled packages of the same or older version are not reinstalled.
        var version = ReadManifest(Path.Combine(folder, ManifestName))?.Version ?? string.Empty;
        try
        {
            Directory.CreateDirectory(RootFolder);
            File.WriteAllText(RemovedMarkerPath(id), version);
        }
        catch (IOException)
        {
            // A missing marker only means a bundled copy may be reinstalled; removal itself must still proceed.
        }
        catch (UnauthorizedAccessException)
        {
        }

        try
        {
            Directory.Delete(folder, true);
            DeleteData(id);
            return RemoveResult.Removed;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        Directory.CreateDirectory(RootFolder);
        File.WriteAllText(PendingRemovalPath(id), id);
        return RemoveResult.PendingRestart;
    }

    internal enum RemoveResult { NotFound, Removed, PendingRestart }

    private static string PendingRemovalPath(string id) => Path.Combine(RootFolder, $"{id}.pending-remove");

    private static string RemovedMarkerPath(string id) => Path.Combine(RootFolder, $"{id}.removed");

    // Removing an extension removes its data too, as it did when data lived in the install folder.
    private static void DeleteData(string id)
    {
        try
        {
            if (Directory.Exists(DataFolderFor(id))) Directory.Delete(DataFolderFor(id), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append(LoadLogFile, $"Extension '{id}' data could not be removed: {ex.Message}");
        }
    }

    private static void ProcessPendingRemovals()
    {
        if (!Directory.Exists(RootFolder)) return;
        foreach (var retired in Directory.GetDirectories(RootFolder, "*.old-*"))
        {
            try { Directory.Delete(retired, true); }
            catch { /* Still locked; try again next start. */ }
        }
        foreach (var marker in Directory.GetFiles(RootFolder, "*.pending-remove"))
        {
            var id = Path.GetFileNameWithoutExtension(marker);
            try
            {
                var folder = InstallFolderFor(id);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                DeleteData(id);
                File.Delete(marker);
            }
            catch
            {
                // Leave the marker so the next start tries again.
            }
        }
    }

    internal const string CatalogReleasesUrl = "https://api.github.com/repos/raynedotstudio/risems-core-extensions/releases";

    // Returns the newest .rmpx asset for each extension across the catalogue's releases (newest release first).
    // Returns an empty list if there are no releases or the API is unreachable.
    internal static async Task<List<CatalogEntry>> FetchCatalogAsync()
    {
        var result = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!NetworkStatus.HasInternetAccess()) return result;
        try
        {
            var http = StreamingHttp.Shared;
            using var listingRequest = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, CatalogReleasesUrl);
            listingRequest.Headers.UserAgent.ParseAdd("RiseMediaPlayer");
            listingRequest.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var listing = await http.SendAsync(listingRequest);
            if (!listing.IsSuccessStatusCode) return result;
            using var doc = JsonDocument.Parse(await listing.Content.ReadAsStringAsync());
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean()) continue;
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith(".rmpx", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!seen.Add(name)) continue;
                    var url = asset.GetProperty("browser_download_url").GetString();
                    if (url == null) continue;
                    var info = await ReadCatalogManifestAsync(http, url, name);
                    if (info == null) continue;
                    result.Add(new CatalogEntry(name, url, info.Id, info.Name, info.Version, info.Glyph, info.IconPath));
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Catalogue lookup failed: {ex.Message}");
        }
        return result;
    }

    // Returns the catalogue packages that are newer than the installed copy of the same extension.
    internal static async Task<List<CatalogEntry>> FindUpdatesAsync()
    {
        var installed = InstalledVersions();
        var updates = new List<CatalogEntry>();
        foreach (var entry in await FetchCatalogAsync())
        {
            if (installed.TryGetValue(entry.Id, out var currentVersion) && IsNewerVersion(entry.Version, currentVersion))
                updates.Add(entry);
        }
        return updates;
    }

    private static readonly Dictionary<string, CatalogManifestInfo> CatalogManifestCache = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record CatalogManifestInfo(string Id, string Name, string Version, string? Glyph, string? IconPath);

    // Reads id, name and version from a package's manifest.json. Results are cached per download URL, so each
    // package is downloaded once per session. Returns null if the manifest can't be read, so the package is skipped.
    private static async Task<CatalogManifestInfo?> ReadCatalogManifestAsync(System.Net.Http.HttpClient http, string url, string fileName)
    {
        if (CatalogManifestCache.TryGetValue(url, out var cached)) return cached;

        var temp = Path.Combine(Path.GetTempPath(), $"risems-probe-{Guid.NewGuid():N}.rmpx");
        try
        {
            using (var response = await http.GetAsync(url))
            {
                if (!response.IsSuccessStatusCode) return null;
                await File.WriteAllBytesAsync(temp, await response.Content.ReadAsByteArrayAsync());
            }
            using var archive = ZipFile.OpenRead(temp);
            var entry = archive.GetEntry(ManifestName);
            if (entry == null) return null;
            ExtensionManifest? manifest;
            using (var stream = entry.Open())
                manifest = JsonSerializer.Deserialize(stream, AppJsonContext.Default.ExtensionManifest);
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id)) return null;
            var iconPath = ExtractCatalogIcon(archive, manifest);
            var info = new CatalogManifestInfo(manifest.Id, string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name, manifest.Version, manifest.Glyph, iconPath);
            CatalogManifestCache[url] = info;
            return info;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not read manifest for {fileName}: {ex.Message}");
            return null;
        }
        finally
        {
            try { File.Delete(temp); } catch { /* Temp file; the OS cleans it up. */ }
        }
    }

    // True when the catalogue version is newer than the installed one. Unparseable versions compare as strings.
    internal static bool IsNewerVersion(string candidate, string installed)
    {
        if (Version.TryParse(candidate, out var c) && Version.TryParse(installed, out var i)) return c > i;
        return string.Compare(candidate, installed, StringComparison.OrdinalIgnoreCase) > 0;
    }

    // Downloads a catalogue package to a temp file and installs it. Returns the installed manifest.
    internal static async Task<ExtensionManifest> InstallFromCatalogAsync(CatalogEntry entry)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"risems-{Guid.NewGuid():N}.rmpx");
        try
        {
            using (var response = await StreamingHttp.Shared.GetAsync(entry.DownloadUrl))
            {
                response.EnsureSuccessStatusCode();
                await File.WriteAllBytesAsync(temp, await response.Content.ReadAsByteArrayAsync());
            }
            return await Task.Run(() => Install(temp));
        }
        finally
        {
            try { File.Delete(temp); } catch { /* Temp file; the OS cleans it up. */ }
        }
    }

    // Lets the user pick a .rmpx file. Returns its path, or null if the user cancelled.
    internal static async Task<string?> PickPackageAsync(IntPtr owner)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, owner);
        picker.FileTypeFilter.Add(".rmpx");
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    // Reads name and version from a local package so the user can confirm before installing. Returns null if unreadable.
    internal static ExtensionManifest? ReadLocalPackage(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.GetEntry(ManifestName);
            if (entry == null) return null;
            using var stream = entry.Open();
            var manifest = JsonSerializer.Deserialize(stream, AppJsonContext.Default.ExtensionManifest);
            return manifest == null || string.IsNullOrWhiteSpace(manifest.Id) ? null : manifest;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not read package {path}: {ex.Message}");
            return null;
        }
    }

    // The shared manifest rules (id, entry, runtime, API version). Throws InvalidDataException with a message fit to show.
    private static CheckedExtensionManifest CheckManifest(byte[] manifestBytes)
    {
        try { return RiseExtensions.ParseManifest(manifestBytes, HostApiVersion); }
        catch (RiseCoreException ex) { throw new InvalidDataException(ex.Message, ex); }
    }

    private static ExtensionManifest? ReadManifest(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, AppJsonContext.Default.ExtensionManifest);
    }
}
