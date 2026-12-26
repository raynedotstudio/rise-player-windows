using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The files the player opens. The core holds the lists.</summary>
public static class MediaFormats
{
    public static IReadOnlyList<string> Extensions { get; } = RiseMedia.Formats.Media.ToArray();

    public static IReadOnlyList<string> SubtitleExtensions { get; } = RiseMedia.Formats.Subtitle.ToArray();

    public static IReadOnlyList<string> AudioExtensions { get; } = RiseMedia.Formats.Audio.ToArray();

    public static bool IsSupported(string path) => RiseMedia.Formats.Media.Contains(Path.GetExtension(path));

    /// <summary>The media files directly in a folder, by name.</summary>
    /// <exception cref="RiseCoreException">The folder cannot be read.</exception>
    internal static string[] FilesIn(string folder) => Ask("media.filesIn", With("folder", folder), Json.StringArray)!;

    public static Task<IReadOnlyList<string>> ReadFolderAsync(string path) => Task.Run<IReadOnlyList<string>>(() =>
    {
        // The files of a DVD belong together: played one by one they are pieces of a film.
        if (DiscAddress.InFolder(path) is { } disc) return [disc];
        var files = FilesIn(path);
        if (files.Length == 0) throw new InvalidOperationException("The selected folder contains no supported media files.");
        return files;
    });
}
