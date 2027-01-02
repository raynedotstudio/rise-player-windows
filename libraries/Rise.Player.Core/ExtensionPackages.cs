using System.Text.Json.Serialization.Metadata;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What an extension says it is. <paramref name="Icon"/> is a PNG file; <paramref name="Glyph"/> is used without one.</summary>
public sealed record ExtensionListing(string Id, string Name, string Version, string Glyph, string? Icon);

/// <summary>A package the catalogue has.</summary>
public sealed record CatalogEntry(string Url, string Id, string Name, string Version, string Glyph, string? Icon);

public enum ExtensionRuntime
{
    /// <summary>A .NET assembly with a <c>[RiseExtension]</c> entry type.</summary>
    Dotnet,
    /// <summary>A native library exporting <c>rise_extension_entry</c>. It has no views.</summary>
    Native,
}

/// <summary>A checked copy of an extension for this process to load: <paramref name="Entry"/> is a file in <paramref name="Folder"/>.</summary>
public sealed record PreparedExtension(string Folder, string Entry, ExtensionRuntime Runtime);

public enum ExtensionRemoval
{
    NotFound,
    Removed,
    /// <summary>Its files are in use, and are removed at the next start.</summary>
    PendingRestart,
}

/// <summary>An extension that was taken away, and what to show of it one last time.</summary>
public sealed record RemovedExtension(ExtensionRemoval Outcome, string? Glyph, string? Icon);

/// <summary>An installed extension at the start of the app. <paramref name="Prepared"/> is null when it may not be loaded.</summary>
public sealed record StartingExtension(string Id, PreparedExtension? Prepared);

internal sealed record ExtensionHostDto(string Root);

internal sealed record ExtensionAnswer<T>(T? Value, string[] Log);

/// <summary>
/// The installed extensions, each in a folder of its own under a root folder. Checking packages and keeping the folders
/// is shared with the macOS and Linux apps. Every method may be called from any thread, and reads or writes files.
/// </summary>
public sealed class ExtensionPackages(string root, Action<string> log)
{
    private readonly ExtensionHostDto host = new(root);

    /// <summary>The installed extensions, in the order of their folders. Damaged ones are left out.</summary>
    public IReadOnlyList<ExtensionListing> Installed() => Ask("installed", [], Json.ExtensionAnswerExtensionListingArray)!;

    /// <summary>Where an extension keeps what it saves.</summary>
    public string DataFolder(string id) => Ask("dataFolder", [("id", id)], Json.ExtensionAnswerString)!;

    /// <summary>Keeps an installed extension's icon where it can still be shown once the extension is gone.</summary>
    public string? KeepIcon(string id) => Ask("keepIcon", [("id", id)], Json.ExtensionAnswerString);

    /// <summary>What a package says it is; null for a file that is no package. It is checked when it is installed.</summary>
    public ExtensionListing? Read(string path) => Ask("read", [("path", path)], Json.ExtensionAnswerExtensionListing);

    /// <summary>Checks a package and puts it in place of the version that is installed. Throws with a message fit to show.</summary>
    public ExtensionListing Install(string path) => Ask("install", [("path", path)], Json.ExtensionAnswerExtensionListing)!;

    /// <summary>
    /// Forgets which extensions were removed before a time (UTC), so that <see cref="InstallBundled"/> installs them again.
    /// </summary>
    public void ForgetRemovedBefore(DateTime time)
    {
        try
        {
            foreach (var marker in new DirectoryInfo(root).EnumerateFiles("*.removed"))
                if (marker.LastWriteTimeUtc < time) marker.Delete();
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was ever installed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not forget the removed extensions: {ex.Message}");
        }
    }

    /// <summary>Installs the packages in a folder that are missing or older, except those the user removed.</summary>
    public void InstallBundled(string folder) => Ask("installBundled", [("folder", folder)], Json.ExtensionAnswerString);

    /// <summary>
    /// Tidies up what an earlier run could not, then copies and checks every installed extension for this process to load,
    /// in this order.
    /// </summary>
    public StartingExtension[] Start() => Ask("start", [], Json.ExtensionAnswerStartingExtensionArray)!;

    /// <summary>Removes an extension and what it saved. Its icon is kept where it can still be shown.</summary>
    public RemovedExtension Remove(string id) => Ask("remove", [("id", id)], Json.ExtensionAnswerRemovedExtension)!;

    /// <summary>
    /// The catalogue's packages that are newer than what is installed, and with <paramref name="withMissing"/> those that
    /// are not. Empty when it cannot be reached.
    /// </summary>
    public Task<CatalogEntry[]> NewerAsync(StreamingClient client, bool withMissing) => client.NewerExtensionsAsync(host, withMissing);

    /// <summary>Downloads a package and installs it. Throws with a message fit to show.</summary>
    public Task<ExtensionListing> InstallAsync(StreamingClient client, CatalogEntry entry) => client.InstallExtensionAsync(host, entry.Url);

    /// <summary>A glyph written as a hex code point, such as <c>E8D6</c>, as text; null when it is not one.</summary>
    public static string? Glyph(string? hex) =>
        string.IsNullOrWhiteSpace(hex) ? null : CoreCall.Ask("extensions.glyph", With("hex", hex), Json.String);

    private T? Ask<T>(string method, (string Name, string Value)[] arguments, JsonTypeInfo<ExtensionAnswer<T>> type)
    {
        var sent = With("host", host, Json.ExtensionHostDto);
        foreach (var (name, value) in arguments) sent.Add(name, value);
        var answer = CoreCall.Ask("extensions." + method, sent, type)!;
        foreach (var line in answer.Log) log(line);
        return answer.Value;
    }
}
