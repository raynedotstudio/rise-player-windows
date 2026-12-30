using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What to do with files and folders that were dropped on the player. Reads them, off the caller's thread.</summary>
public static class DroppedFiles
{
    /// <summary>What to play of them: the files, and the films of which a folder has the disc.</summary>
    public static Task<string[]> ToPlayAsync(IEnumerable<string> paths) => AskAsync("media.droppedToPlay", "paths", paths);

    /// <summary>What to add to the queue, with every file in the folders.</summary>
    public static Task<string[]> ToQueueAsync(IEnumerable<string> paths) => AskAsync("media.droppedToQueue", "paths", paths);

    /// <summary>The films of which a folder has the disc.</summary>
    public static Task<string[]> FilmsInAsync(IEnumerable<string> folders) => AskAsync("media.filmsIn", "folders", folders);

    private static Task<string[]> AskAsync(string method, string name, IEnumerable<string> paths)
    {
        var given = paths.ToArray();
        return Task.Run(() => Ask(method, With(name, given, Json.StringArray), Json.StringArray)!);
    }
}
