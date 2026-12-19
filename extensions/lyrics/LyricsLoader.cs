using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.Lyrics;

// Owns the whole lyric load for one track: local file, online fallback, embed, credits and display rows.
internal sealed class LyricsLoader
{
    internal const string UnisonSource = "Unison";
    internal const string LrcmuxSource = "lrcmux";
    internal const string LrclibSource = "LRCLIB";

    private int version;
    private CancellationTokenSource? activeLoad;
    private IReadOnlyList<LyricLine> lines = Array.Empty<LyricLine>();
    private IReadOnlyList<LyricLineDto> displayLines = Array.Empty<LyricLineDto>();
    private string source = "";
    private string submitter = "";
    private string submitterKeyId = "";
    private string videoId = "";

    internal string PlainText => string.Join(Environment.NewLine, lines.Select(l => l.Text));

    // Index of the last timed display row that has started at this position, or -1 before the first one.
    internal int ActiveIndex(long positionMs)
    {
        var active = -1;
        for (var i = 0; i < displayLines.Count; i++)
        {
            var row = displayLines[i];
            if (!row.HasTimestamp) continue;
            if (row.TimeMs > positionMs) break;
            active = i;
        }
        return active;
    }

    internal async Task<LyricsStateDto> LoadAsync(LoadRequest request)
    {
        var token = ++version;
        var previous = activeLoad;
        var cts = new CancellationTokenSource();
        activeLoad = cts;
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        var ct = cts.Token;
        try
        {
            lines = Array.Empty<LyricLine>();
            source = submitter = submitterKeyId = videoId = "";

            var isRemote = !string.IsNullOrWhiteSpace(request.Path) && request.Path.Contains("://", StringComparison.Ordinal);
            var local = isRemote
                ? Array.Empty<LyricLine>()
                : await Task.Run(() => LyricFileReader.Load(request.Path));
            if (token != version || ct.IsCancellationRequested) return Snapshot();
            lines = local;

            var untimedOnly = request.InternetUntimed && lines.Count > 0 && !lines.Any(l => l.HasTimestamp);
            var needsOnline = lines.Count == 0 || untimedOnly;
            if (needsOnline && request.InternetFallback && !string.IsNullOrWhiteSpace(request.Title))
            {
                // Untimed text is replaced, not kept as a fallback, so it is dropped before the online lookup.
                if (untimedOnly) lines = Array.Empty<LyricLine>();
                try
                {
                    await FetchOnlineAsync(request, ct);
                }
                catch (OperationCanceledException)
                {
                    return Snapshot();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Online lyrics failed: {ex}");
                }
                if (token != version || ct.IsCancellationRequested) return Snapshot();
            }

            displayLines = BuildDisplayLines(request);
            return Snapshot();
        }
        finally
        {
            if (ReferenceEquals(activeLoad, cts)) activeLoad = null;
            cts.Dispose();
        }
    }

    // Tries Unison, lrcmux and LRCLIB in parallel so streamed tracks never wait sequentially on multiple HTTP round-trips.
    private async Task FetchOnlineAsync(LoadRequest request, CancellationToken ct)
    {
        var isRemote = !string.IsNullOrWhiteSpace(request.Path) && request.Path.Contains("://", StringComparison.Ordinal);
        var duration = isRemote ? 0 : await Task.Run(() => LyricFileReader.GetDurationSeconds(request.Path), ct);

        var lrcmuxTask = request.Lrcmux
            ? LrcmuxLyrics.TryFetchAsync(request.Title, request.Artist, request.Album, duration, ct)
            : Task.FromResult<LrcmuxLyrics.Result?>(null);

        var lrclibTask = request.Lrclib
            ? OnlineLyrics.TryFetchAsync(request.Title, request.Artist, request.Album, duration, ct)
            : Task.FromResult<OnlineLyrics.Result?>(null);

        if (request.Unison)
        {
            var plain = await OnlineLyrics.TryFetchPlainAsync(request.Title, request.Artist, request.Album, duration, ct);
            ct.ThrowIfCancellationRequested();
            var referenceLines = plain?.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            var unison = await UnisonLyrics.TryFetchAsync(request.Title, request.Artist, request.Album, referenceLines, ct);
            ct.ThrowIfCancellationRequested();
            if (unison != null)
            {
                lines = unison.Lines;
                source = UnisonSource;
                submitter = unison.Submitter;
                submitterKeyId = unison.SubmitterKeyId;
                videoId = unison.VideoId;
                return;
            }
        }

        if (request.Lrcmux)
        {
            var lrcmux = await lrcmuxTask;
            ct.ThrowIfCancellationRequested();
            if (lrcmux != null)
            {
                lines = lrcmux.Lines;
                source = string.IsNullOrWhiteSpace(lrcmux.SourceName)
                    ? LrcmuxSource
                    : $"{LrcmuxSource} ({lrcmux.SourceName})";
                TryEmbedInBackground(request, isRemote, lrcmux.SyncedText);
                return;
            }
        }

        if (request.Lrclib)
        {
            var online = await lrclibTask;
            ct.ThrowIfCancellationRequested();
            if (online != null)
            {
                lines = online.Lines;
                source = LrclibSource;
                TryEmbedInBackground(request, isRemote, online.SyncedText);
            }
        }
    }

    private static void TryEmbedInBackground(LoadRequest request, bool isRemote, string syncedText)
    {
        if (request.Embed && !isRemote && !string.IsNullOrWhiteSpace(syncedText))
            _ = Task.Run(() => LyricFileReader.TryEmbed(request.Path, syncedText));
    }

    // Leading "..." when the first lyric starts after 0, and a credits block after the last lyric. Display only, never saved.
    private IReadOnlyList<LyricLineDto> BuildDisplayLines(LoadRequest request)
    {
        var rows = new List<LyricLineDto>();
        if (lines.Count == 0) return rows;

        var first = lines.FirstOrDefault(l => l.HasTimestamp);
        if (first != null && first.TimeMs > 0) rows.Add(new LyricLineDto(0, "...", true, null));

        rows.AddRange(LyricsWire.ToDto(lines));

        var credits = BuildCredits(request);
        if (!string.IsNullOrEmpty(credits))
        {
            var last = lines.LastOrDefault(l => l.HasTimestamp);
            rows.Add(new LyricLineDto((last?.TimeMs ?? 0) + 1, credits, last != null, null));
        }
        return rows;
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

    private LyricsStateDto Snapshot() => new(
        displayLines,
        IsLoading: false,
        HasMedia: true,
        Source: source,
        VideoId: videoId,
        Submitter: submitter,
        SubmitterKeyId: submitterKeyId);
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
    bool Embed);
