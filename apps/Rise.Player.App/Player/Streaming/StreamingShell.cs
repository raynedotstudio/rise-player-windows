using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Windows' side of the streaming client, which is its log: the shared core does the rest itself.</summary>
internal sealed class StreamingShell : IRiseClientShell
{
    /// <summary>The app's client. Asking it nothing costs nothing: the sign-ins are read when they are first needed.</summary>
    internal static StreamingClient Client { get; } = Open();

    private StreamingShell()
    {
    }

    private static StreamingClient Open() => new(
        AppFolders.Here.Data, AppFolders.Here.Cache, new StreamingShell(), RiseCoreTasks.Network | RiseCoreTasks.Secrets | RiseCoreTasks.Browser);

    public void Log(string line) => AppLog.Append("streaming.log", line);
}
