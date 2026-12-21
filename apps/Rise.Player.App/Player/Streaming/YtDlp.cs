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

namespace Rise.App.Player;

// mpv hands YouTube links to yt-dlp. Without it on PATH those links cannot play.
internal static class YtDlp
{
    private static readonly Lazy<string?> Executable = new(FindOnPath);
    private static readonly SemaphoreSlim ProcessSlots = new(6, 6);
    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> TrackCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<AlbumEntry>>>> AlbumCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string AudioUrl, DateTimeOffset ExpiresAt)> DirectAudioCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<string?>> DirectAudioInFlight = new(StringComparer.Ordinal);

    internal static bool IsInstalled() => Executable.Value is not null;

    // Resolves an Apple/Spotify track to the official YouTube Music upload, or null when no reliable match is found.
    internal static Task<string?> ResolveTrackAsync(MusicTrack track, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled()) return Task.FromResult<string?>(null);
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{track.Title}\n{track.Artist}\n{track.Album}\n{(long)track.Duration.TotalSeconds}");
        var lazy = TrackCache.GetOrAdd(key, _ => new Lazy<Task<string?>>(
            () => ResolveTrackCoreAsync(track), LazyThreadSafetyMode.ExecutionAndPublication));
        return AwaitTrackAsync(key, lazy, cancellationToken);
    }

    private static async Task<string?> AwaitTrackAsync(string key, Lazy<Task<string?>> lazy, CancellationToken cancellationToken)
    {
        try
        {
            var result = await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (result is null) TrackCache.TryRemove(key, out _);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    private static async Task<string?> ResolveTrackCoreAsync(MusicTrack track)
    {
        // One search process gets titles, channels and durations for the top hits. The scorer picks the studio recording.
        var candidates = await SearchCandidatesAsync(track).ConfigureAwait(false);
        var bestId = YouTubeMatchScorer.PickBest(track, candidates);
        if (bestId is not null)
        {
            var watchUrl = YouTubeMusicSearch.WatchUrl(bestId);
            PreloadDirectAudioUrl(watchUrl);
            return watchUrl;
        }

        // Search missed or all durations were outside tolerance; try the official album as a slower fallback.
        var albumId = await FindInOfficialAlbumAsync(track).ConfigureAwait(false);
        if (albumId is null) return null;
        var albumWatchUrl = YouTubeMusicSearch.WatchUrl(albumId);
        PreloadDirectAudioUrl(albumWatchUrl);
        return albumWatchUrl;
    }

    private static void PreloadDirectAudioUrl(string watchUrl)
    {
        _ = Task.Run(async () =>
        {
            try { await ResolveDirectAudioUrlAsync(watchUrl).ConfigureAwait(false); }
            catch { /* Preload is best-effort. */ }
        });
    }

    private static async Task<IReadOnlyList<YouTubeCandidate>> SearchCandidatesAsync(MusicTrack track)
    {
        var query = AppleMusicLinkParser.BuildSearchQuery(track);
        var entries = await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", $"ytsearch3:{query}"]).ConfigureAwait(false);
        var candidates = new List<YouTubeCandidate>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Id is null || entry.Title is null || !YouTubeMusicSearch.IsVideoId(entry.Id)) continue;
            candidates.Add(new YouTubeCandidate(entry.Id, entry.Title, entry.Duration));
        }
        return candidates;
    }

    // Searches for the Apple album, then looks for a YouTube Music album with the same name that holds the track.
    private static async Task<string?> FindInOfficialAlbumAsync(MusicTrack track)
    {
        if (string.IsNullOrWhiteSpace(track.Album)) return null;
        var key = $"{track.Artist}\n{track.Album}".ToLowerInvariant();
        var lazy = AlbumCache.GetOrAdd(key, _ => new Lazy<Task<IReadOnlyList<AlbumEntry>>>(
            () => LoadAlbumEntriesAsync(track.Artist, track.Album), LazyThreadSafetyMode.ExecutionAndPublication));
        var albums = await lazy.Value.ConfigureAwait(false);
        foreach (var album in albums)
        {
            if (!YouTubeAlbumMatcher.IsSameAlbum(track.Album, album.Name)) continue;
            var trackId = YouTubeAlbumMatcher.FindTrackId(track.Title, album.Tracks);
            if (trackId is not null) return trackId;
        }
        return null;
    }

    private static async Task<IReadOnlyList<AlbumEntry>> LoadAlbumEntriesAsync(string artist, string album)
    {
        var albumQuery = $"{artist} {album}";
        var hits = await RunRawAsync(["--no-warnings", "--flat-playlist", "--dump-json", "--playlist-end", "5",
            YouTubeMusicSearch.SearchUrl(albumQuery)]).ConfigureAwait(false);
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

    // Extracts and caches the direct audio stream URL so mpv can open it immediately without spawning ytdl_hook.
    internal static async Task<string?> ResolveDirectAudioUrlAsync(string watchUrl, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled() || string.IsNullOrWhiteSpace(watchUrl)) return null;
        if (DirectAudioCache.TryGetValue(watchUrl, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.AudioUrl;

        var task = DirectAudioInFlight.GetOrAdd(watchUrl, static url => ResolveDirectAudioUncachedAsync(url));
        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DirectAudioInFlight.TryRemove(new KeyValuePair<string, Task<string?>>(watchUrl, task));
        }
    }

    private static async Task<string?> ResolveDirectAudioUncachedAsync(string watchUrl)
    {
        var output = await RunAsync(new[] { "--no-warnings", "--no-playlist", "-f", "bestaudio/best", "-g", watchUrl }).ConfigureAwait(false);
        var directUrl = output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(directUrl) || !Uri.TryCreate(directUrl, UriKind.Absolute, out _))
            return null;

        DirectAudioCache[watchUrl] = (directUrl, DateTimeOffset.UtcNow.AddHours(2));
        return directUrl;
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
    private sealed record RawEntry(string? Id, string? Title, string Url, string? PlaylistTitle, TimeSpan Duration);

    private sealed record AlbumEntry(string Name, IReadOnlyList<(string Id, string Title)> Tracks);

    private static async Task<IReadOnlyList<RawEntry>> RunRawAsync(string[] arguments)
    {
        var output = await RunAsync(arguments).ConfigureAwait(false);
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
    private static async Task<string?> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
    {
        var executable = Executable.Value;
        if (executable is null) return null;

        await ProcessSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            psi.ArgumentList.Add("--no-cache-dir");
            psi.ArgumentList.Add("--user-agent");
            psi.ArgumentList.Add("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0");
            foreach (var argument in arguments) psi.ArgumentList.Add(argument);

            using var process = Process.Start(psi);
            if (process is null) return null;
            // Background searches must never make playback controls or track switches feel laggy.
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }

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
                return null;
            }
            var stdout = await output.ConfigureAwait(false);
            _ = await errors.ConfigureAwait(false);
            return process.ExitCode == 0 ? stdout : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ProcessSlots.Release();
        }
    }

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
                var duration = root.TryGetProperty("duration", out var durationProp) && durationProp.TryGetDouble(out var seconds)
                    ? TimeSpan.FromSeconds(seconds)
                    : TimeSpan.Zero;
                entries.Add(new RawEntry(
                    ReadString(root, "id"),
                    ReadString(root, "title"),
                    ReadString(root, "url") ?? string.Empty,
                    ReadString(root, "playlist_title"),
                    duration));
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
