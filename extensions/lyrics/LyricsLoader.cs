using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.Lyrics;

// Owns the whole lyric load for one track: local file, online fallback, embed, credits and display rows.
// What has been loaded is one immutable object swapped under a lock, so the highlight timer never sees half of a newer load.
internal sealed class LyricsLoader
{
    internal const string UnisonSource = "Unison";
    internal const string LrcmuxSource = "lrcmux";
    internal const string LrclibSource = "LRCLIB";

    // Lines from one place, with the attribution to show for them.
    private sealed record SourcedLyrics(
        IReadOnlyList<LyricLine> Lines,
        string Source = "",
        string SourceName = "",
        string SourceUrl = "",
        string Submitter = "",
        string SubmitterKeyId = "",
        string VideoId = "")
    {
        internal static readonly SourcedLyrics None = new(Array.Empty<LyricLine>());
    }

    private sealed record LoadedLyrics(SourcedLyrics Lyrics, IReadOnlyList<LyricLineDto> DisplayLines, int[] TimedDisplayIndices)
    {
        internal static readonly LoadedLyrics Empty = new(SourcedLyrics.None, Array.Empty<LyricLineDto>(), Array.Empty<int>());
    }

    private readonly object sync = new();
    private CancellationTokenSource? activeLoad;
    private volatile LoadedLyrics current = LoadedLyrics.Empty;

    internal string PlainText => string.Join(Environment.NewLine, current.Lyrics.Lines.Select(l => l.Text));

    internal int DisplayLineCount => current.DisplayLines.Count;

    // Index of the last timed display row that has started at this position, or -1 before the first one.
    internal int ActiveIndex(long positionMs)
    {
        var loaded = current;
        var indices = loaded.TimedDisplayIndices;
        if (indices.Length == 0) return -1;

        var lo = 0;
        var hi = indices.Length - 1;
        var result = -1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            var displayIdx = indices[mid];
            if (loaded.DisplayLines[displayIdx].TimeMs <= positionMs)
            {
                result = displayIdx;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return result;
    }

    // Returns null when a newer load replaced this one. The caller must then leave the panel alone, because the newer load owns it.
    internal async Task<LyricsStateDto?> LoadAsync(LoadRequest request, Action<LyricsStateDto>? onLoading = null)
    {
        var cts = new CancellationTokenSource();
        var ct = cts.Token;
        CancellationTokenSource? previous;
        lock (sync)
        {
            previous = activeLoad;
            activeLoad = cts;
            current = LoadedLyrics.Empty;
        }
        // The previous load can finish and dispose its source just before this.
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }

        try
        {
            var isRemote = IsRemote(request.Path);
            var lyrics = isRemote
                ? SourcedLyrics.None
                : new SourcedLyrics(await Task.Run(() => LyricFileReader.Load(request.Path)));
            if (!IsActive(cts)) return null;

            var untimedOnly = request.InternetUntimed && lyrics.Lines.Count > 0 && !lyrics.Lines.Any(l => l.HasTimestamp);
            var needsOnline = lyrics.Lines.Count == 0 || untimedOnly;
            if (needsOnline && request.InternetFallback && !string.IsNullOrWhiteSpace(request.Title))
            {
                // Untimed text is replaced, not kept as a fallback, so it is dropped before the online lookup.
                lyrics = SourcedLyrics.None;
                onLoading?.Invoke(ToState(LoadedLyrics.Empty, isLoading: true));
                try
                {
                    lyrics = await FetchOnlineAsync(request, isRemote, ct) ?? SourcedLyrics.None;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Online lyrics failed: {ex}");
                }
            }

            // Credits read the composers from the file, so the rows are built off the caller's (UI) thread.
            var lines = lyrics.Lines;
            var rows = await Task.Run(() => BuildDisplayLines(request, lines));
            var loaded = new LoadedLyrics(lyrics, rows, BuildTimedIndices(rows));
            lock (sync)
            {
                if (!ReferenceEquals(activeLoad, cts)) return null;
                current = loaded;
            }
            return ToState(loaded);
        }
        finally
        {
            lock (sync)
            {
                if (ReferenceEquals(activeLoad, cts)) activeLoad = null;
            }
            // Stops lookups that were still running when another provider's result was used.
            cts.Cancel();
            cts.Dispose();
        }
    }

    private bool IsActive(CancellationTokenSource load)
    {
        lock (sync) return ReferenceEquals(activeLoad, load);
    }

    private static bool IsRemote(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.Contains("://", StringComparison.Ordinal);

    // Tries Unison, lrcmux and LRCLIB in parallel so streamed tracks never wait sequentially on multiple HTTP round-trips.
    private static async Task<SourcedLyrics?> FetchOnlineAsync(LoadRequest request, bool isRemote, CancellationToken ct)
    {
        var duration = isRemote ? 0 : await Task.Run(() => LyricFileReader.GetDurationSeconds(request.Path), ct);

        var unisonTask = request.Unison
            ? UnisonLyrics.TryFetchAsync(
                request.Title,
                request.Artist,
                request.Album,
                token => OnlineLyrics.TryFetchPlainLinesAsync(request.Title, request.Artist, request.Album, duration, token),
                ct)
            : Task.FromResult<UnisonLyrics.Result?>(null);

        var lrcmuxTask = request.Lrcmux
            ? LrcmuxLyrics.TryFetchAsync(request.Title, request.Artist, request.Album, duration, ct)
            : Task.FromResult<LrcmuxLyrics.Result?>(null);

        var lrclibTask = request.Lrclib
            ? OnlineLyrics.TryFetchAsync(request.Title, request.Artist, request.Album, duration, ct)
            : Task.FromResult<OnlineLyrics.Result?>(null);

        var unison = await unisonTask;
        ct.ThrowIfCancellationRequested();
        if (unison != null)
        {
            return new SourcedLyrics(
                unison.Lines,
                UnisonSource,
                Submitter: unison.Submitter,
                SubmitterKeyId: unison.SubmitterKeyId,
                VideoId: unison.VideoId);
        }

        var lrcmux = await lrcmuxTask;
        ct.ThrowIfCancellationRequested();
        if (lrcmux != null)
        {
            TryEmbedInBackground(request, isRemote, lrcmux.SyncedText);
            return new SourcedLyrics(lrcmux.Lines, LrcmuxSource, lrcmux.SourceName, lrcmux.SourceUrl);
        }

        var online = await lrclibTask;
        ct.ThrowIfCancellationRequested();
        if (online == null) return null;
        TryEmbedInBackground(request, isRemote, online.SyncedText);
        return new SourcedLyrics(online.Lines, LrclibSource, SourceUrl: "https://lrclib.net");
    }

    private static void TryEmbedInBackground(LoadRequest request, bool isRemote, string syncedText)
    {
        if (request.Embed && !isRemote && !string.IsNullOrWhiteSpace(syncedText))
            _ = Task.Run(() => LyricFileReader.TryEmbed(request.Path, syncedText));
    }

    // Leading "..." when the first lyric starts after 0, and a credits block after the last lyric. Display only, never saved.
    private static IReadOnlyList<LyricLineDto> BuildDisplayLines(LoadRequest request, IReadOnlyList<LyricLine> lines)
    {
        var rows = new List<LyricLineDto>();
        if (lines.Count == 0) return rows;

        var first = lines.FirstOrDefault(l => l.HasTimestamp);
        if (first != null && first.TimeMs > 0) rows.Add(new LyricLineDto(0, "...", true, null));

        rows.AddRange(LyricsWire.ToDto(lines));

        if (request.ShowCredits)
        {
            var credits = BuildCredits(request);
            if (!string.IsNullOrEmpty(credits))
            {
                var last = lines.LastOrDefault(l => l.HasTimestamp);
                rows.Add(new LyricLineDto((last?.TimeMs ?? 0) + 1, credits, last != null, null));
            }
        }
        return rows;
    }

    private static int[] BuildTimedIndices(IReadOnlyList<LyricLineDto> rows)
    {
        var indices = new List<int>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].HasTimestamp) indices.Add(i);
        }
        return indices.ToArray();
    }

    private static string BuildCredits(LoadRequest request)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.Title)) parts.Add(request.Title);
        if (!string.IsNullOrWhiteSpace(request.Album)) parts.Add(request.Album);
        if (!string.IsNullOrWhiteSpace(request.Artist)) parts.Add(request.Artist);
        var writers = LyricFileReader.ReadComposers(request.Path);
        if (writers.Count > 0) parts.Add(ResourceStrings.Format("Lyrics_Written_By", string.Join(", ", writers)));
        return string.Join(Environment.NewLine, parts);
    }

    private static LyricsStateDto ToState(LoadedLyrics loaded, bool isLoading = false) => new(
        loaded.DisplayLines,
        IsLoading: isLoading,
        HasMedia: true,
        Source: loaded.Lyrics.Source,
        SourceName: loaded.Lyrics.SourceName,
        SourceUrl: loaded.Lyrics.SourceUrl,
        VideoId: loaded.Lyrics.VideoId,
        Submitter: loaded.Lyrics.Submitter,
        SubmitterKeyId: loaded.Lyrics.SubmitterKeyId);
}

// What the player asks for when a track starts. Settings are passed in so the extension does not read the player's settings file.
internal sealed record LoadRequest(
    string Path,
    string Title,
    string Artist,
    string Album,
    bool InternetFallback,
    bool InternetUntimed,
    bool Unison,
    bool Lrcmux,
    bool Lrclib,
    bool Embed,
    bool ShowCredits);
