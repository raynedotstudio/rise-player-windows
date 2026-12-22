using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage;

namespace Rise.App.Player;

/// <summary>A direct media URL extracted by yt-dlp, with the user agent its signature is bound to.</summary>
internal sealed record DirectStream(string Url, string? UserAgent);

// mpv hands YouTube links to yt-dlp. Without it on PATH those links cannot play.
internal static class YtDlp
{
    internal const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0";

    private static readonly Lazy<string?> Executable = new(FindOnPath);
    // Background work (searches, preloads) and work the listener is waiting on use separate slots,
    // so expanding a long album never queues the track that was just picked behind it.
    private static readonly SemaphoreSlim BackgroundSlots = new(4, 4);
    private static readonly SemaphoreSlim UrgentSlots = new(2, 2);
    // A long playlist resolves every one of its songs, so there is room for several.
    private static readonly SessionLookupCache<string> TrackCache = new(capacity: 4096);
    // Searches that ran are kept whether or not they found the video, so one with no official upload goes straight
    // to its preview the next time. A search that could not run is not kept, and is tried again.
    private static readonly SessionLookupCache<VideoSearch> VideoCache = new();
    private static readonly SessionLookupCache<IReadOnlyList<AlbumEntry>> AlbumCache = new();
    private static readonly ConcurrentDictionary<string, (DirectStream Stream, DateTimeOffset UsableUntil)> DirectCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<DirectStream?>> DirectInFlight = new(StringComparer.Ordinal);
    private static readonly Lazy<RiseResolutionCache?> Matches = new(OpenMatches);
    private static readonly Lazy<string?> CacheFolder = new(FindCacheFolder);
    // Watch URLs that came from the match cache, so a video that has gone can be searched for again.
    private static readonly ConcurrentDictionary<string, MusicTrack> RememberedSources = new(StringComparer.Ordinal);

    internal static bool IsInstalled() => Executable.Value is not null;

    /// <summary>
    /// yt-dlp's own cache (the YouTube player's signature functions). Reusing it saves a player
    /// download and a JavaScript challenge solve on every extraction. Null when unavailable.
    /// </summary>
    internal static string? CacheDirectory => CacheFolder.Value;

    // Resolves an Apple/Spotify track to the official YouTube Music upload, or null when no reliable match is found.
    internal static Task<string?> ResolveTrackAsync(MusicTrack track, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled()) return Task.FromResult<string?>(null);
        return TrackCache.GetOrAddAsync(SessionKey(track), () => ResolveTrackCoreAsync(track), cancellationToken);
    }

    private static string SessionKey(MusicTrack track) => string.Create(CultureInfo.InvariantCulture,
        $"{track.Title}\n{track.Artist}\n{track.Album}\n{(long)track.Duration.TotalSeconds}");

    private static async Task<string?> ResolveTrackCoreAsync(MusicTrack track)
    {
        // A track matched in an earlier session starts without a search.
        if (Remembered(track) is { } rememberedId)
        {
            var rememberedUrl = YouTubeMusicSearch.WatchUrl(rememberedId);
            RememberedSources[rememberedUrl] = track;
            return rememberedUrl;
        }

        // One search process gets titles, channels and durations for the top hits. The scorer picks the studio recording.
        var candidates = await SearchCandidatesAsync(track).ConfigureAwait(false);
        // Search missed or all durations were outside tolerance; the official album is a slower fallback.
        var videoId = YouTubeMatchScorer.PickBest(track, candidates)
            ?? await FindInOfficialAlbumAsync(track).ConfigureAwait(false);
        if (videoId is null) return null;
        Remember(track, videoId);
        return YouTubeMusicSearch.WatchUrl(videoId);
    }

    /// <summary>Forgets a track's remembered match, for one whose video no longer plays.</summary>
    internal static void ForgetMatch(MusicTrack track)
    {
        TrackCache.Remove(SessionKey(track));
        try { Matches.Value?.Remove(track.Title, track.Artist, track.Album, track.Duration); }
        catch (RiseCoreException ex) { AppLog.Append("streaming.log", $"Match cache remove failed: {ex.Message}"); }
    }

    private static string? Remembered(MusicTrack track)
    {
        try { return Matches.Value?.Get(track.Title, track.Artist, track.Album, track.Duration); }
        catch (RiseCoreException ex)
        {
            AppLog.Append("streaming.log", $"Match cache read failed: {ex.Message}");
            return null;
        }
    }

    private static void Remember(MusicTrack track, string videoId)
    {
        try { Matches.Value?.Put(track.Title, track.Artist, track.Album, track.Duration, videoId); }
        catch (RiseCoreException ex) { AppLog.Append("streaming.log", $"Match cache write failed: {ex.Message}"); }
    }

    private static RiseResolutionCache? OpenMatches()
    {
        try { return RiseResolutionCache.Open(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "streaming-matches.json")); }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Match cache unavailable: {ex.Message}");
            return null;
        }
    }

    private static string? FindCacheFolder()
    {
        try
        {
            var folder = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "yt-dlp");
            Directory.CreateDirectory(folder);
            // mpv's ytdl-raw-options are comma separated, so a folder with a comma cannot be passed there.
            return folder.Contains(',') ? null : folder;
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"yt-dlp cache folder unavailable: {ex.Message}");
            return null;
        }
    }

    private static async Task<IReadOnlyList<YouTubeCandidate>> SearchCandidatesAsync(MusicTrack track)
    {
        var query = AppleMusicLinkParser.BuildSearchQuery(track);
        return ToCandidates(await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", $"ytsearch3:{query}"]).ConfigureAwait(false));
    }

    private static List<YouTubeCandidate> ToCandidates(IReadOnlyList<RawEntry> entries)
    {
        var candidates = new List<YouTubeCandidate>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Id is null || entry.Title is null || !YouTubeMusicSearch.IsVideoId(entry.Id)) continue;
            candidates.Add(new YouTubeCandidate(entry.Id, entry.Title, entry.Duration, entry.Channel));
        }
        return candidates;
    }

    private const int MusicVideoSearchHits = 5;

    // A search for a music video that ran: the link that plays it, or none when no hit was confidently the video.
    private sealed record VideoSearch(string? WatchUrl);

    /// <summary>
    /// Finds a music video's official upload on YouTube, as a link to YouTube itself so it plays as video. Null when
    /// yt-dlp is missing or no hit is confidently the video. The answer is kept for the session only: the saved match
    /// cache describes audio matches.
    /// </summary>
    internal static async Task<string?> ResolveMusicVideoAsync(MusicTrack video, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled()) return null;
        var search = await VideoCache.GetOrAddAsync(SessionKey(video), () => SearchMusicVideoAsync(video), cancellationToken).ConfigureAwait(false);
        return search?.WatchUrl;
    }

    // Null when the search could not run or came back empty (yt-dlp failed or timed out), which says nothing about
    // whether the video is on YouTube.
    private static async Task<VideoSearch?> SearchMusicVideoAsync(MusicTrack video)
    {
        var query = MusicVideoMatchScorer.SearchQuery(video.Title, video.Artist);
        // Someone is waiting on the video they just picked, so the search does not queue behind background work.
        var entries = await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", $"ytsearch{MusicVideoSearchHits}:{query}"], urgent: true).ConfigureAwait(false);
        if (entries.Count == 0) return null;
        var videoId = MusicVideoMatchScorer.PickBest(ToCandidates(entries), video.Title, video.Artist, video.Duration);
        return new VideoSearch(videoId is null ? null : YouTubeMusicSearch.VideoWatchUrl(videoId));
    }

    // Searches for the Apple album, then looks for a YouTube Music album with the same name that holds the track.
    private static async Task<string?> FindInOfficialAlbumAsync(MusicTrack track)
    {
        if (string.IsNullOrWhiteSpace(track.Album)) return null;
        var key = $"{track.Artist}\n{track.Album}".ToLowerInvariant();
        var albums = await AlbumCache.GetOrAddAsync(key, () => LoadAlbumEntriesAsync(track.Artist, track.Album)).ConfigureAwait(false);
        foreach (var album in albums ?? Array.Empty<AlbumEntry>())
        {
            if (!YouTubeAlbumMatcher.IsSameAlbum(track.Album, album.Name)) continue;
            var trackId = YouTubeAlbumMatcher.FindTrackId(track.Title, album.Tracks);
            if (trackId is not null) return trackId;
        }
        return null;
    }

    // Null when the search itself gave nothing, which is tried again next time.
    private static async Task<IReadOnlyList<AlbumEntry>?> LoadAlbumEntriesAsync(string artist, string album)
    {
        var albumQuery = $"{artist} {album}";
        var hits = await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", "--playlist-end", "5",
            YouTubeMusicSearch.SearchUrl(albumQuery)]).ConfigureAwait(false);
        if (hits.Count == 0) return null;
        var albumUrls = hits.Select(hit => hit.Url)
            .Where(url => url.Contains("/browse/MPRE", StringComparison.Ordinal))
            .Take(3)
            .ToList();
        if (albumUrls.Count == 0) return Array.Empty<AlbumEntry>();

        var loaded = await Task.WhenAll(albumUrls.Select(LoadAlbumAsync)).ConfigureAwait(false);
        return loaded.Where(entry => entry is not null).Select(entry => entry!).ToArray();
    }

    private static async Task<AlbumEntry?> LoadAlbumAsync(string albumUrl)
    {
        var entries = await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", albumUrl]).ConfigureAwait(false);
        if (entries.Count == 0) return null;
        var playlistTitle = entries.Select(entry => entry.PlaylistTitle).FirstOrDefault(title => title is not null);
        var albumName = playlistTitle is null ? null : YouTubeAlbumMatcher.AlbumName(playlistTitle);
        if (albumName is null) return null;
        var tracks = entries
            .Where(entry => entry.Id is not null && entry.Title is not null)
            .Select(entry => (entry.Id!, entry.Title!))
            .ToArray();
        return new AlbumEntry(albumName, tracks);
    }

    /// <summary>A still-usable direct stream for a watch URL that was extracted earlier, without waiting.</summary>
    internal static DirectStream? CachedDirectAudio(string watchUrl) =>
        DirectCache.TryGetValue(watchUrl, out var cached) && cached.UsableUntil > DateTimeOffset.UtcNow ? cached.Stream : null;

    /// <summary>Drops a direct stream that failed to play, so the next attempt extracts a fresh one.</summary>
    internal static void ForgetDirectAudio(string watchUrl) => DirectCache.TryRemove(watchUrl, out _);

    /// <summary>
    /// Extracts (or reuses) the direct audio stream for a watch URL, so mpv opens it at once
    /// instead of running its own yt-dlp hook. Null when yt-dlp cannot extract one.
    /// </summary>
    internal static async Task<DirectStream?> ResolveDirectAudioAsync(string watchUrl, bool urgent, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled() || string.IsNullOrWhiteSpace(watchUrl)) return null;
        if (CachedDirectAudio(watchUrl) is { } cached) return cached;

        var task = DirectInFlight.GetOrAdd(watchUrl, url => ExtractDirectAudioAsync(url, urgent));
        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (task.IsCompleted) DirectInFlight.TryRemove(new KeyValuePair<string, Task<DirectStream?>>(watchUrl, task));
        }
    }

    private static async Task<DirectStream?> ExtractDirectAudioAsync(string watchUrl, bool urgent)
    {
        try
        {
            var output = await RunAsync(new[] { "--no-warnings", "--no-playlist", "-f", "bestaudio/best",
                "--print", "%(url)s\t%(http_headers.User-Agent|)s", watchUrl }, urgent: urgent).ConfigureAwait(false);
            var parts = output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault()?.Split('\t', 2);
            var url = parts?[0];
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                // A remembered match that no longer extracts is forgotten, so the next play searches again.
                if (RememberedSources.TryRemove(watchUrl, out var track)) ForgetMatch(track);
                return null;
            }

            var userAgent = parts!.Length > 1 ? Clean(parts[1]) : string.Empty;
            var stream = new DirectStream(url, userAgent.Length == 0 ? null : userAgent);
            DirectCache[watchUrl] = (stream, RiseStreams.UsableUntil(url, DateTimeOffset.UtcNow));
            return stream;
        }
        finally
        {
            DirectInFlight.TryRemove(watchUrl, out _);
        }
    }

    // Reads the title, artist, album and thumbnail of a YouTube Music watch link. Null when yt-dlp can't read it.
    internal static async Task<RemoteTrackInfo?> MusicMetadataAsync(string url, CancellationToken cancellationToken = default)
    {
        var lines = await RunPrintAsync("%(title)s\t%(artist,uploader,channel)s\t%(album)s\t%(thumbnail)s", new[] { url }, cancellationToken).ConfigureAwait(false);
        var parts = lines.FirstOrDefault()?.Split('\t', 4);
        if (parts is not { Length: 4 } || string.IsNullOrWhiteSpace(parts[0])) return null;
        return new RemoteTrackInfo(parts[0], Clean(parts[1]), Clean(parts[2]), Clean(parts[3]));
    }

    // A raw yt-dlp entry from a search or playlist. Album entries carry their own playlist title.
    private sealed record RawEntry(string? Id, string? Title, string Url, string? PlaylistTitle, TimeSpan Duration, string Channel);

    private sealed record AlbumEntry(string Name, IReadOnlyList<(string Id, string Title)> Tracks);

    private static async Task<IReadOnlyList<RawEntry>> RunRawAsync(string[] arguments, bool urgent = false)
    {
        var output = await RunAsync(arguments, urgent: urgent).ConfigureAwait(false);
        return output is null ? Array.Empty<RawEntry>() : ParseRawLines(output);
    }

    // Runs yt-dlp with --print over the given URLs in one process and returns each non-empty output line.
    private static async Task<IReadOnlyList<string>> RunPrintAsync(string template, IEnumerable<string> urls, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "--no-warnings", "--skip-download", "--print", template };
        arguments.AddRange(urls);
        var output = await RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        return output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? Array.Empty<string>();
    }

    // Returns stdout, or null when yt-dlp is missing, fails, times out or is cancelled.
    private static async Task<string?> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default, bool urgent = false)
    {
        var executable = Executable.Value;
        if (executable is null) return null;

        var slots = urgent ? UrgentSlots : BackgroundSlots;
        await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var psi = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("--no-config");
            if (CacheDirectory is { } cacheDirectory)
            {
                psi.ArgumentList.Add("--cache-dir");
                psi.ArgumentList.Add(cacheDirectory);
            }
            else
            {
                psi.ArgumentList.Add("--no-cache-dir");
            }
            psi.ArgumentList.Add("--user-agent");
            psi.ArgumentList.Add(UserAgent);
            foreach (var argument in arguments) psi.ArgumentList.Add(argument);

            using var process = Process.Start(psi);
            if (process is null) return null;
            // Background searches must never make playback controls or track switches feel laggy.
            if (!urgent)
            {
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            }

            // Drain both pipes together so a noisy yt-dlp cannot block on a full stderr buffer.
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                if (!cancellationToken.IsCancellationRequested) AppLog.Append("streaming.log", "yt-dlp took too long and was stopped.");
                return null;
            }
            var stdout = await output.ConfigureAwait(false);
            var stderr = await errors.ConfigureAwait(false);
            if (process.ExitCode == 0) return stdout;
            AppLog.Append("streaming.log", $"yt-dlp failed ({process.ExitCode}): {LastLine(stderr)}");
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"yt-dlp could not run: {ex.Message}");
            return null;
        }
        finally
        {
            slots.Release();
        }
    }

    // yt-dlp ends with the reason it failed; what comes before is progress.
    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "no reason given";

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }

    // yt-dlp prints the literal text "NA" for fields it doesn't have.
    private static string Clean(string value) => value is "NA" or "None" ? string.Empty : value;

    private static List<RawEntry> ParseRawLines(string output)
    {
        var entries = new List<RawEntry>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                // A live stream or premiere has a null duration, which is not a number to read.
                var duration = root.TryGetProperty("duration", out var durationProp) &&
                    durationProp.ValueKind == JsonValueKind.Number && durationProp.TryGetDouble(out var seconds)
                    ? TimeSpan.FromSeconds(seconds)
                    : TimeSpan.Zero;
                entries.Add(new RawEntry(
                    ReadString(root, "id"),
                    ReadString(root, "title"),
                    ReadString(root, "url") ?? string.Empty,
                    ReadString(root, "playlist_title"),
                    duration,
                    ReadString(root, "channel") ?? ReadString(root, "uploader") ?? string.Empty));
            }
            catch (JsonException) { }
        }
        return entries;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? FindOnPath()
    {
        foreach (var candidate in Candidates())
        {
            try { if (File.Exists(candidate)) return candidate; }
            catch (ArgumentException) { }
        }
        return null;

        static IEnumerable<string> Candidates()
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return Path.Combine(dir.Trim('"'), "yt-dlp.exe");
                yield return Path.Combine(dir.Trim('"'), "yt-dlp");
            }
        }
    }
}
