using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>
/// What the fused library is doing, for the setting and the notice to show: reading a service's library, how many songs
/// it has, or that a read failed. <see cref="Total"/> is how many a read will bring, or 0 while that is not known.
/// </summary>
internal sealed record StreamingLibraryStatus(StreamingProvider? Provider, int SongCount, bool IsReading, bool ReadFailed, int Total = 0)
{
    internal static readonly StreamingLibraryStatus Off = new(null, 0, IsReading: false, ReadFailed: false);

    /// <summary>How far a read has come, in words. The service only says how many songs there are once it answers.</summary>
    internal string ReadingText => Provider is not { } provider ? ""
        : Total > 0 ? Strings.Format("Notice_ReadingLibrary.Text", StreamingProviderNames.Of(provider), Math.Min(SongCount, Total).ToString("N0"), Total.ToString("N0"))
        : Strings.Format("Settings_FusedLibrary_Reading.Text", StreamingProviderNames.Of(provider), SongCount.ToString("N0"));
}

/// <summary>
/// The fused library as saved on disk: whose library it is, when it was read, its songs, and the
/// <see cref="Format"/> it was read in, so a copy missing details a newer version reads is read again.
/// <see cref="Coverless"/> names the albums no cover could be found for, which are not looked up again until
/// <see cref="CoverlessUntil"/>.
/// </summary>
internal sealed record StreamingLibraryCache(StreamingProvider Provider, DateTimeOffset FetchedAt, StreamingLibrarySong[] Songs, int Format = 0,
    string[]? Coverless = null, DateTimeOffset CoverlessUntil = default);

/// <summary>
/// The songs saved in the signed-in streaming service's library, which the fused library adds to the local one.
/// Read in the background and kept on disk, so the library shows them at once on the next start, even offline.
/// </summary>
internal static class StreamingLibraryStore
{
    private const int MaxSongs = 20_000;
    private const int AppleMusicPageSize = 100;
    private const int SpotifyPageSize = 50;

    // 1: Apple Music songs carry their catalog song's release year and genre. 2: covers that expire are replaced.
    private const int CacheFormat = 2;
    private static readonly TimeSpan LookAgainForCovers = TimeSpan.FromDays(14);

    // Covers are looked up behind everything else, with a rest between them, so the pages being used come first.
    private static readonly TimeSpan CoverPause = TimeSpan.FromMilliseconds(120);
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
            var stored = ReadCache();
            var lostCovers = DropLostCovers(ref stored);
            Apply(stored);
            if (IsWanted() && (lostCovers || cache is not { } saved || saved.Provider != StreamingSessionStore.SignedInProvider || saved.Format != CacheFormat || DateTimeOffset.UtcNow - saved.FetchedAt > RefreshAfter))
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

    /// <summary>True while the library should have the signed-in service's songs in it.</summary>
    internal static bool IsWanted() =>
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

            var before = cache?.Provider == provider ? cache : null;
            var known = StreamingLibraryCovers.CoversByAlbum(before?.Songs ?? []);
            var fresh = new StreamingLibraryCache(provider.Value, DateTimeOffset.UtcNow, StreamingLibraryCovers.Fill(songs, known), CacheFormat,
                before?.Coverless, before?.CoverlessUntil ?? default);
            if (!Keep(fresh, cancellationToken)) return;
            AppLog.Append("streaming.log", $"Fused library: read {songs.Length} songs from {provider}.");
            if (await FindCoversAsync(fresh, cancellationToken).ConfigureAwait(false) is { } covered) Keep(covered, cancellationToken);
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

    // Saves a library and makes it current. False when a sign-out in the meantime has deleted the saved copy, which must
    // not come back.
    private static bool Keep(StreamingLibraryCache library, CancellationToken cancellationToken)
    {
        lock (Gate)
        {
            if (cancellationToken.IsCancellationRequested) return false;
            WriteCache(library);
        }
        Apply(library);
        return true;
    }

    // Finds a cover that lasts for each album the service gave none for. A picture whose link expires is kept as a file
    // while the link works, and the rest are looked up in the service's catalog. Null when there was nothing to do.
    private static async Task<StreamingLibraryCache?> FindCoversAsync(StreamingLibraryCache library, CancellationToken cancellationToken)
    {
        var lookAgain = DateTimeOffset.UtcNow > library.CoverlessUntil;
        var coverless = new HashSet<string>(lookAgain ? [] : library.Coverless ?? [], StringComparer.Ordinal);
        var albums = StreamingLibraryCovers.AlbumsWithoutCovers(library.Songs)
            .Where(song => !string.IsNullOrWhiteSpace(song.ArtworkUrl) || !coverless.Contains(StreamingLibraryCovers.AlbumOf(song).Text))
            .ToArray();
        if (albums.Length == 0) return null;

        var session = StreamingSessionStore.Load(library.Provider);
        var catalog = library.Provider == StreamingProvider.AppleMusic && AppleMusicApi.IsUsable(session) ? new AppleMusicCatalog(session) : null;
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var song in albums)
        {
            var album = StreamingLibraryCovers.AlbumOf(song);
            if (await SaveCoverAsync(song.ArtworkUrl, album).ConfigureAwait(false) is { } file)
            {
                found[album.Text] = file;
            }
            else if (catalog is not null)
            {
                var results = await catalog.SearchAsync($"{album.Artist} {album.Title}".Trim(), SearchCategory.Albums, offset: 0, cancellationToken).ConfigureAwait(false);
                if (results is not null)
                {
                    if (StreamingLibraryCovers.CoverAmong(results.Albums, album) is { } cover) found[album.Text] = cover;
                    else coverless.Add(album.Text);
                }
            }
            await Task.Delay(CoverPause, cancellationToken).ConfigureAwait(false);
        }
        AppLog.Append("streaming.log", $"Fused library: found covers for {found.Count} of {albums.Length} albums without one.");
        return library with
        {
            Songs = StreamingLibraryCovers.Fill(library.Songs, found),
            Coverless = coverless.ToArray(),
            CoverlessUntil = lookAgain ? DateTimeOffset.UtcNow + LookAgainForCovers : library.CoverlessUntil,
        };
    }

    private static async Task<string?> SaveCoverAsync(string? url, StreamingAlbumKey album)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.IsFile) return null;
        if (await AppleMusicPages.DownloadAsync(address, RequestPriority.List).ConfigureAwait(false) is not { Length: > 0 } picture) return null;
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("library-cover:" + album.Text)))[..32];
        var folder = ArtworkCache.FolderFor(ArtworkCache.AlbumFolder, PlayerSettingsStore.Instance.LoadCacheAlbumArt());
        try
        {
            return (await ArtworkCache.StoreImageAsync(folder, name, picture).ConfigureAwait(false)).AbsoluteUri;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Append("streaming.log", $"Fused library: could not keep a cover: {ex.Message}");
            return null;
        }
    }

    // Covers kept as files go when the user clears saved artwork. True when any had gone, so they are found again.
    private static bool DropLostCovers(ref StreamingLibraryCache? library)
    {
        if (library is null) return false;
        var lost = library.Songs
            .Select(song => song.ArtworkUrl)
            .Where(url => url is not null && url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Where(url => !File.Exists(new Uri(url!).LocalPath))
            .ToHashSet(StringComparer.Ordinal);
        if (lost.Count == 0) return false;
        library = library with { Songs = library.Songs.Select(song => lost.Contains(song.ArtworkUrl) ? song with { ArtworkUrl = null } : song).ToArray() };
        return true;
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
            ReportProgress(StreamingProvider.AppleMusic, songs.Count, page.Total);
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
            ReportProgress(StreamingProvider.Spotify, songs.Count, page.Total);
            if (!page.HasMore) break;
        }
        return Distinct(songs);
    }

    private static void ReportProgress(StreamingProvider provider, int count, int total) =>
        SetStatus(new StreamingLibraryStatus(provider, count, IsReading: true, ReadFailed: false, Math.Min(total, MaxSongs)));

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
