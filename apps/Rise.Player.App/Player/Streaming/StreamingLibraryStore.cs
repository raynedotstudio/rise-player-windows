using System;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal static class StreamingLibraryStatusText
{
    /// <summary>How far a read has come, in words. The service only says how many songs there are once it answers.</summary>
    internal static string ReadingText(this StreamingLibraryStatus status) => status.Provider is not { } provider ? ""
        : status.Total > 0 ? Strings.Format("Notice_ReadingLibrary.Text", StreamingProviderNames.Of(provider), Math.Min(status.SongCount, status.Total).ToString("N0"), status.Total.ToString("N0"))
        : Strings.Format("Settings_FusedLibrary_Reading.Text", StreamingProviderNames.Of(provider), status.SongCount.ToString("N0"));
}

/// <summary>
/// The songs saved in the signed-in streaming service's library, which the fused library adds to the local one. The
/// shared client reads and keeps them; this tells it what the settings say, and tells the pages on the UI thread.
/// </summary>
internal static class StreamingLibraryStore
{
    private static IUiDispatcher? dispatcher;
    private static int version;

    /// <summary>Raised on the UI thread after the fused songs change, so library pages and search can re-read the catalog.</summary>
    internal static event EventHandler? Changed;

    /// <summary>Raised on the UI thread when <see cref="Status"/> changes.</summary>
    internal static event EventHandler? StatusChanged;

    /// <summary>What the fused library is doing now. Reading a large library takes a while, so the setting shows its progress.</summary>
    internal static StreamingLibraryStatus Status => StreamingShell.Client.LibraryStatus;

    /// <summary>Changes whenever the fused songs may have, so the catalog knows to rebuild.</summary>
    internal static int Version => Volatile.Read(ref version);

    /// <summary>The service whose songs are in the library now, or null when the fused library adds none.</summary>
    internal static StreamingProvider? ActiveProvider => StreamingShell.Client.FusedProvider;

    /// <summary>The cover of a fused song, for rows that only know its path.</summary>
    internal static string? CoverOf(string path) => StreamingShell.Client.LibraryCover(path);

    /// <summary>Loads the saved library, which is read again when it is out of date. Call once, on the UI thread, at startup.</summary>
    internal static void Start(IUiDispatcher uiDispatcher)
    {
        dispatcher = uiDispatcher;
        StreamingShell.Client.LibraryChanged += OnLibraryChanged;
        StreamingShell.Client.LibraryStatusChanged += OnStatusChanged;
        _ = Task.Run(SettingsChanged);
    }

    /// <summary>Call after the fused library or streaming is turned on or off, or saved artwork is.</summary>
    internal static void SettingsChanged() => StreamingShell.Client.FuseLibrary(
        IsOn, ArtworkCache.FolderFor(ArtworkCache.AlbumFolder, PlayerSettingsStore.Instance.LoadCacheAlbumArt()));

    private static bool IsOn => PlayerSettingsStore.Instance.FusedLibrary && PlayerSettingsStore.Instance.StreamingEnabled;

    /// <summary>True while the library has Apple Music's songs, and so its playlists, in it.</summary>
    internal static bool HasAppleMusic => IsOn && StreamingSessionStore.SignedInProvider == StreamingProvider.AppleMusic;

    private static void OnLibraryChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref version);
        dispatcher?.Enqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    private static void OnStatusChanged(object? sender, EventArgs e) =>
        dispatcher?.Enqueue(() => StatusChanged?.Invoke(null, EventArgs.Empty));
}
