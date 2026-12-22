using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>What the fused library is doing, for the setting to show: reading a service's library, how many songs it has, or that a read failed.</summary>
internal sealed record StreamingLibraryStatus(StreamingProvider? Provider, int SongCount, bool IsReading, bool ReadFailed)
{
    internal static readonly StreamingLibraryStatus Off = new(null, 0, IsReading: false, ReadFailed: false);
}

/// <summary>
/// The fused library as saved on disk: whose library it is, when it was read, its songs, and the
/// <see cref="Format"/> it was read in, so a copy missing details a newer version reads is read again.
/// </summary>
internal sealed record StreamingLibraryCache(StreamingProvider Provider, DateTimeOffset FetchedAt, StreamingLibrarySong[] Songs, int Format = 0);

/// <summary>
/// The songs saved in the signed-in streaming service's library, which the fused library adds to the local one.
/// Read in the background and kept on disk, so the library shows them at once on the next start, even offline.
/// </summary>
internal static class StreamingLibraryStore
{
    private const int MaxSongs = 20_000;
    private const int AppleMusicPageSize = 100;
    private const int SpotifyPageSize = 50;

    // 1: Apple Music songs carry their catalog song's release year and genre.
    private const int CacheFormat = 1;
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(6);

    // Spotify limits how fast the web player's token may ask; a short pause between pages keeps well inside it.
    private static readonly TimeSpan SpotifyPagePause = TimeSpan.FromMilliseconds(250);

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "streaming-library.json");

    private static readonly object Gate = new();
    private static StreamingLibraryCache? cache;
    private static IReadOnlyDictionary<string, string> artwork = new Dictionary<string, string>(StringComparer.Ordinal);
    private static IReadOnlyCollection<string> paths = Array.Empty<string>();
    private static CancellationTokenSource? refreshCts;
    private static IUiDispatcher? dispatcher;
    private static int version;
    private static StreamingLibraryStatus status = StreamingLibraryStatus.Off;

    /// <summary>Raised on the UI thread after the fused songs change, so library pages and search can re-read the catalog.</summary>
    internal static event EventHandler? Changed;

    /// <summary>Raised on the UI thread when <see cref="Status"/> changes.</summary>
    internal static event EventHandler? StatusChanged;

    /// <summary>What the fused library is doing now. Reading a large library takes a while, so the setting shows its progress.</summary>
    internal static StreamingLibraryStatus Status => status;

    /// <summary>Changes whenever <see cref="CatalogSongs"/> may have, so the catalog knows to rebuild.</summary>
    internal static int Version => Volatile.Read(ref version);

    /// <summary>The songs to add to the library: none unless the fused library is on, streaming is on and the service is signed in.</summary>
    internal static IReadOnlyList<RemoteLibrarySong> CatalogSongs
    {
        get
        {
            var current = ActiveCache();
            return current is null
                ? Array.Empty<RemoteLibrarySong>()
                : current.Songs.Select(song => new RemoteLibrarySong(
                    song.Path, song.Title, song.Album, song.Artist, song.Genre,
                    song.Year, song.TrackNumber, song.DurationMs, song.AddedMs)).ToArray();
        }
    }

    /// <summary>The service whose songs are in the library now, or null when the fused library adds none.</summary>
    internal static StreamingProvider? ActiveProvider => ActiveCache() is { Songs.Length: > 0 } current ? current.Provider : null;

    /// <summary>The paths of the songs in the library now, for showing only those.</summary>
    internal static IReadOnlyCollection<string> ActivePaths =>
        ActiveCache() is null ? Array.Empty<string>() : paths;

    /// <summary>The cover of a fused song, for library cards and rows that have no file to read one from.</summary>
    internal static bool TryGetArtworkUrl(string path, out string url) => artwork.TryGetValue(path, out url!);

    /// <summary>Loads the saved library and reads it again when it is out of date. Call once, on the UI thread, at startup.</summary>
    internal static void Start(IUiDispatcher uiDispatcher)
    {
        dispatcher = uiDispatcher;
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        _ = Task.Run(() =>
        {
            Apply(ReadCache());
            if (IsWanted() && (cache is not { } saved || saved.Provider != StreamingSessionStore.SignedInProvider || saved.Format != CacheFormat || DateTimeOffset.UtcNow - saved.FetchedAt > RefreshAfter))
                StartRefresh();
        });
    }

    /// <summary>Call after the fused library or streaming is turned on or off.</summary>
    internal static void SettingsChanged()
    {
        if (!IsWanted()) CancelRefresh();
        Publish();
        SetStatus(SettledStatus());
        if (IsWanted()) StartRefresh();
    }

    private static void OnSessionChanged(object? sender, StreamingProvider provider)
    {
        if (StreamingSessionStore.HasSignedIn(provider))
        {
            if (IsWanted()) StartRefresh();
            return;
        }
        // Signed out: a read in progress stops, and that service's songs leave the library and the disk.
        CancelRefresh();
        if (cache?.Provider == provider)
        {
            TryDeleteCache();
            Apply(null);
        }
        else
        {
            SetStatus(SettledStatus());
        }
        // The read that was stopped may have been the other service's.
        if (IsWanted()) StartRefresh();
    }

    private static bool IsWanted() =>
        PlayerSettingsStore.Instance.FusedLibrary &&
        PlayerSettingsStore.Instance.StreamingEnabled &&
        StreamingSessionStore.SignedInProvider is not null;

    private static StreamingLibraryCache? ActiveCache() =>
        cache is { } current && IsWanted() && StreamingSessionStore.SignedInProvider == current.Provider ? current : null;

    private static void StartRefresh()
    {
        CancellationToken token;
        lock (Gate)
        {
            refreshCts?.Cancel();
            refreshCts?.Dispose();
            refreshCts = new CancellationTokenSource();
            token = refreshCts.Token;
        }
        _ = RefreshAsync(token);
    }

    private static void CancelRefresh()
    {
        lock (Gate)
        {
            refreshCts?.Cancel();
            refreshCts?.Dispose();
            refreshCts = null;
        }
    }

    private static async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var provider = StreamingSessionStore.SignedInProvider;
            if (provider is null) return;
            SetStatus(new StreamingLibraryStatus(provider, 0, IsReading: true, ReadFailed: false));
            var songs = provider == StreamingProvider.AppleMusic
                ? await ReadAppleMusicAsync(cancellationToken).ConfigureAwait(false)
                : await ReadSpotifyAsync(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;
            // A failed read keeps the last good library rather than showing part of it.
            if (songs is null)
            {
                SetStatus(new StreamingLibraryStatus(provider, ActiveCache()?.Songs.Length ?? 0, IsReading: false, ReadFailed: true));
                AppLog.Append("streaming.log", $"Fused library: could not read the {provider} library; keeping the saved copy.");
                return;
            }

            var fresh = new StreamingLibraryCache(provider.Value, DateTimeOffset.UtcNow, songs, CacheFormat);
            lock (Gate)
            {
                // A sign-out in the meantime has deleted the saved copy, which must not come back.
                if (cancellationToken.IsCancellationRequested) return;
                WriteCache(fresh);
            }
            Apply(fresh);
            AppLog.Append("streaming.log", $"Fused library: read {songs.Length} songs from {provider}.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus(new StreamingLibraryStatus(StreamingSessionStore.SignedInProvider, ActiveCache()?.Songs.Length ?? 0, IsReading: false, ReadFailed: true));
            AppLog.Append("streaming.log", $"Fused library: could not read the streaming library: {ex.Message}");
        }
    }

    private static async Task<StreamingLibrarySong[]?> ReadAppleMusicAsync(CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (!AppleMusicApi.IsUsable(session)) return null;

        var songs = new List<StreamingLibrarySong>();
        for (var offset = 0; songs.Count < MaxSongs; offset += AppleMusicPageSize)
        {
            var json = await AppleMusicApi.GetAsync(session, $"me/library/songs?limit={AppleMusicPageSize}&offset={offset}&include=catalog", cancellationToken)
                .ConfigureAwait(false);
            if (json is null) return null;
            var page = StreamingLibraryParser.ParseAppleMusicSongs(json);
            songs.AddRange(page.Songs);
            ReportProgress(StreamingProvider.AppleMusic, songs.Count);
            if (!page.HasMore) break;
        }
        return Distinct(songs);
    }

    private static async Task<StreamingLibrarySong[]?> ReadSpotifyAsync(CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        if (session is null || string.IsNullOrWhiteSpace(session.AccessToken)) return null;

        var songs = new List<StreamingLibrarySong>();
        for (var offset = 0; songs.Count < MaxSongs; offset += SpotifyPageSize)
        {
            if (offset > 0) await Task.Delay(SpotifyPagePause, cancellationToken).ConfigureAwait(false);
            var json = await SpotifyPathfinder.QueryAsync(
                session,
                "fetchLibraryTracks",
                new Dictionary<string, object?> { ["offset"] = offset, ["limit"] = SpotifyPageSize },
                cancellationToken).ConfigureAwait(false);
            if (json is null) return null;
            var page = StreamingLibraryParser.ParseSpotifyLikedSongs(json, offset);
            songs.AddRange(page.Songs);
            ReportProgress(StreamingProvider.Spotify, songs.Count);
            if (!page.HasMore) break;
        }
        return Distinct(songs);
    }

    private static void ReportProgress(StreamingProvider provider, int count) =>
        SetStatus(new StreamingLibraryStatus(provider, count, IsReading: true, ReadFailed: false));

    private static void SetStatus(StreamingLibraryStatus next)
    {
        status = next;
        if (dispatcher is { } ui) ui.Enqueue(() => StatusChanged?.Invoke(null, EventArgs.Empty));
    }

    private static StreamingLibraryStatus SettledStatus() =>
        ActiveCache() is { } current
            ? new StreamingLibraryStatus(current.Provider, current.Songs.Length, IsReading: false, ReadFailed: false)
            : StreamingLibraryStatus.Off;

    private static StreamingLibrarySong[] Distinct(List<StreamingLibrarySong> songs) =>
        songs.DistinctBy(song => song.Path, StringComparer.Ordinal).Take(MaxSongs).ToArray();

    // Makes a library current: queue and now playing learn each song's details, then the library pages re-read.
    private static void Apply(StreamingLibraryCache? next)
    {
        cache = next;
        var covers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var song in next?.Songs ?? Array.Empty<StreamingLibrarySong>())
        {
            StreamingService.Instance.Register(song.Path, new RemoteTrackInfo(song.Title, song.Artist, song.Album, song.ArtworkUrl));
            if (!string.IsNullOrWhiteSpace(song.ArtworkUrl)) covers[song.Path] = song.ArtworkUrl;
        }
        artwork = covers;
        paths = next?.Songs.Select(song => song.Path).ToArray() ?? Array.Empty<string>();
        Publish();
        SetStatus(SettledStatus());
    }

    private static void Publish()
    {
        Interlocked.Increment(ref version);
        if (dispatcher is { } ui) ui.Enqueue(() => Changed?.Invoke(null, EventArgs.Empty));
        else Changed?.Invoke(null, EventArgs.Empty);
    }

    private static StreamingLibraryCache? ReadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            using var stream = File.OpenRead(CachePath);
            return JsonSerializer.Deserialize(stream, AppJsonContext.Default.StreamingLibraryCache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Append("streaming.log", $"Fused library: could not read the saved library: {ex.Message}");
            return null;
        }
    }

    // Writes through a temporary file so a crash never leaves a half-written library.
    private static void WriteCache(StreamingLibraryCache library)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var temp = CachePath + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, library, AppJsonContext.Default.StreamingLibraryCache);
            File.Move(temp, CachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append("streaming.log", $"Fused library: could not save the library: {ex.Message}");
        }
    }

    private static void TryDeleteCache()
    {
        try
        {
            File.Delete(CachePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append("streaming.log", $"Fused library: could not delete the saved library: {ex.Message}");
        }
    }
}
