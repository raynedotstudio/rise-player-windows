using System;
using System.IO;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage;

namespace Rise.App.Player;

/// <summary>Windows' side of the streaming client, which is its log: the shared core does the rest itself.</summary>
internal sealed class StreamingShell : IRiseClientShell
{
    /// <summary>The app's client. Asking it nothing costs nothing: the sign-ins are read when they are first needed.</summary>
    internal static StreamingClient Client { get; } = Open();

    private StreamingShell()
    {
    }

    private static StreamingClient Open()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiseMediaPlayer");
        var client = new StreamingClient(folder, CacheFolder(), new StreamingShell(), RiseCoreTasks.Network | RiseCoreTasks.Secrets | RiseCoreTasks.Browser);
        NetworkStatus.Follow(client.SetOnline);
        return client;
    }

    // Windows may clear this folder. The app has one only while it is packaged.
    private static string CacheFolder()
    {
        try
        {
            return ApplicationData.Current.LocalCacheFolder.Path;
        }
        catch (InvalidOperationException)
        {
            return Path.Combine(Path.GetTempPath(), "RiseMediaPlayer");
        }
    }

    public void Log(string line) => AppLog.Append("streaming.log", line);
}
