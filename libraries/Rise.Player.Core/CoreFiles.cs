using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Files the player keeps, named and written the same way on every platform.</summary>
public static class CoreFiles
{
    /// <summary>A name for something made from a media file, such as its cover. It changes when the file does.</summary>
    public static string MediaKey(string path) => Ask("files.mediaKey", With("path", path), Json.String)!;

    /// <summary>Keeps a picture in a folder under a key, and gives its file. Nobody ever reads one half written.</summary>
    public static string KeepPicture(string folder, string key, ReadOnlySpan<byte> picture) =>
        RiseCall.Invoke("files.keepPicture", With("folder", folder).Add("key", key), picture, Json.String)!;

    /// <summary>Deletes the pictures used longest ago until those left take up no more than so many bytes.</summary>
    public static long TrimPictures(string folder, long most) =>
        Ask("files.trimPictures", With("folder", folder).Add("most", most, Json.Int64), Json.Int64);

    /// <summary>
    /// Moves files to the recycle bin, from which they can still be taken back. Gives those that have none or are refused
    /// by it: they stay where they are, so the listener can be asked before they are deleted for good.
    /// </summary>
    public static string[] MoveToBin(IEnumerable<string> paths) =>
        Ask("system.moveToBin", With("paths", paths.ToArray(), Json.StringArray), Json.StringArray)!;

    /// <summary>The scripts and libraries in a folder that mpv can load, by name.</summary>
    public static string[] Plugins(string folder) => Ask("files.plugins", With("folder", folder), Json.StringArray)!;

    /// <summary>Whether mpv can load a file. It is only read; nothing in it runs.</summary>
    public static bool IsPlugin(string path) => Ask("files.isPlugin", With("path", path), Json.Boolean);
}
