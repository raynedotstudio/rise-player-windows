using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What became of files that were picked as plugins.</summary>
/// <param name="Imported">The copies, for mpv to load.</param>
/// <param name="Rejected">The names of the files that are no plugins.</param>
public sealed record ImportedPlugins(string[] Imported, string[] Rejected);

/// <summary>Files the player keeps, named and written the same way on every platform.</summary>
public static class CoreFiles
{
    /// <summary>A name for the bytes of something: the same ones always have the same.</summary>
    public static string NameFor(ReadOnlySpan<byte> bytes) => RiseCall.Invoke("files.nameFor", null, bytes, Json.String)!;

    /// <summary>
    /// The cover of a media file, from the file or a picture beside it, kept in a folder; null when it has none.
    /// </summary>
    public static string? CoverOf(string path, string folder) => Ask("media.cover", With("path", path).Add("folder", folder), Json.String);

    /// <summary>A name for what is kept of a disc. Without an id it goes by the drive and the album.</summary>
    public static string DiscKey(string discId, string device, string album) =>
        Ask("cd.key", With("discId", discId).Add("device", device).Add("album", album), Json.String)!;

    /// <summary>Keeps a picture in a folder under a key, and gives its file. Nobody ever reads one half written.</summary>
    public static string KeepPicture(string folder, string key, ReadOnlySpan<byte> picture) =>
        RiseCall.Invoke("files.keepPicture", With("folder", folder).Add("key", key), picture, Json.String)!;

    /// <summary>
    /// Moves files to the recycle bin, from which they can still be taken back. Gives those that have none or are refused
    /// by it: they stay where they are, so the listener can be asked before they are deleted for good.
    /// </summary>
    public static string[] MoveToBin(IEnumerable<string> paths) =>
        Ask("system.moveToBin", With("paths", paths.ToArray(), Json.StringArray), Json.StringArray)!;

    /// <summary>The scripts and libraries in a folder that mpv can load, by name.</summary>
    public static string[] Plugins(string folder) => Ask("files.plugins", With("folder", folder), Json.StringArray)!;

    /// <summary>Copies the plugins among some files to the folder that mpv loads them from. They are only read; nothing in them runs.</summary>
    public static ImportedPlugins ImportPlugins(IEnumerable<string> files, string folder) =>
        Ask("files.importPlugins", With("files", files.ToArray(), Json.StringArray).Add("folder", folder), Json.ImportedPlugins)!;

    /// <summary>Deletes files for good, as far as the first that cannot be, which throws. One that is gone already is no problem.</summary>
    public static void Delete(IEnumerable<string> paths) => Ask("system.delete", With("paths", paths.ToArray(), Json.StringArray), Json.JsonElement);

    /// <summary>A small PNG of a cover, as base64, for an extension to find colours in; null when it cannot be read.</summary>
    public static string? CoverSample(byte[] cover) => RiseCall.Invoke("visualiser.coverSample", null, cover, Json.String);

    /// <summary>The picked folders that can join a library with the known ones: those that exist and are not in it yet.</summary>
    public static string[] NewLibraryFolders(string[] known, IEnumerable<string> picked) =>
        Ask("library.newFolders", With("known", known, Json.StringArray).Add("picked", picked.ToArray(), Json.StringArray), Json.StringArray)!;
}
