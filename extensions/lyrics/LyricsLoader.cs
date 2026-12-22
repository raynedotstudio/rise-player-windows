using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.Lyrics;

// Owns the whole lyric load for one track: local file, online fallback, embed, credits and the panel's rows.
// What has been loaded is one immutable object swapped under a lock, so nobody sees half of a newer load.
internal sealed class LyricsLoader
{
    internal const string UnisonSource = "Unison";
    internal const string LrcmuxSource = "lrcmux";
    internal const string LrclibSource = "LRCLIB";

    // Lines from one place, with the credit to show for them.
    private sealed record SourcedLyrics(IReadOnlyList<LyricLine> Lines, LyricsCredit Credit)
    {
        internal static readonly SourcedLyrics None = new([], LyricsCredit.None);
    }

    private sealed record LoadedLyrics(IReadOnlyList<LyricLine> Lines, LyricsState State)
    {
        internal static readonly LoadedLyrics Empty = new([], LyricsState.Empty);
    }

    private readonly object sync = new();
    private CancellationTokenSource? activeLoad;
    private volatile LoadedLyrics current = LoadedLyrics.Empty;

    internal string PlainText => string.Join(Environment.NewLine, current.Lines.Select(l => l.Text));

    internal int RowCount => current.State.Rows.Count;

    // Returns null when a newer load replaced this one. The caller must then leave the panel alone, because the newer load owns it.
    internal async Task<LyricsState?> LoadAsync(LoadRequest request, Action<LyricsState>? onLoading = null)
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
                : new SourcedLyrics(await Task.Run(() => LyricFileReader.Load(request.Path)), LyricsCredit.None);
            if (!IsActive(cts)) return null;

            var untimedOnly = request.InternetUntimed && lyrics.Lines.Count > 0 && !lyrics.Lines.Any(l => l.HasTimestamp);
            var needsOnline = lyrics.Lines.Count == 0 || untimedOnly;
            if (needsOnline && request.InternetFallback && !string.IsNullOrWhiteSpace(request.Title))
            {
                // Untimed text is replaced, not kept as a fallback, so it is dropped before the online lookup.
                lyrics = SourcedLyrics.None;
                onLoading?.Invoke(LyricsState.Loading);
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

            var lines = lyrics.Lines;
            var rows = LyricTimeline.Build(lines);
            var loaded = new LoadedLyrics(lines, new LyricsState(rows, lyrics.Credit, IsLoading: false));
            lock (sync)
            {
                if (!ReferenceEquals(activeLoad, cts)) return null;
                current = loaded;
            }
            return loaded.State;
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

    /// <summary>
    /// The state with everyone who made the song added: from the file's tags, and from MusicBrainz when lyrics may be
    /// looked up online. Null when there is nobody to add, or another song has been loaded since.
    /// </summary>
    internal async Task<LyricsState?> LoadPeopleAsync(LoadRequest request, LyricsState shown, CancellationToken cancellationToken)
    {
        if (!request.ShowCredits || shown.Rows.Count == 0) return null;
        var (people, duration) = await Task.Run(() => (FileCredits.Read(request.Path), LyricFileReader.GetDurationSeconds(request.Path)), cancellationToken);
        if (request.InternetFallback)
            people = people.With(await MusicBrainzCredits.FetchAsync(new(request.Title, request.Artist, request.Album, duration), cancellationToken));
        if (people.IsEmpty) return null;
        lock (sync)
        {
            if (!ReferenceEquals(current.State, shown)) return null;
            current = current with { State = shown with { People = people } };
            return current.State;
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
                new LyricsCredit(UnisonSource, Submitter: unison.Submitter, SubmitterKeyId: unison.SubmitterKeyId, VideoId: unison.VideoId));
        }

        var lrcmux = await lrcmuxTask;
        ct.ThrowIfCancellationRequested();
        if (lrcmux != null)
        {
            TryEmbedInBackground(request, isRemote, lrcmux.SyncedText);
            return new SourcedLyrics(lrcmux.Lines, new LyricsCredit(LrcmuxSource, lrcmux.SourceName, lrcmux.SourceUrl));
        }

        var online = await lrclibTask;
        ct.ThrowIfCancellationRequested();
        if (online == null) return null;
        TryEmbedInBackground(request, isRemote, online.SyncedText);
        return new SourcedLyrics(online.Lines, new LyricsCredit(LrclibSource, SourceUrl: "https://lrclib.net"));
    }

    private static void TryEmbedInBackground(LoadRequest request, bool isRemote, string syncedText)
    {
        if (request.Embed && !isRemote && !string.IsNullOrWhiteSpace(syncedText))
            _ = Task.Run(() => LyricFileReader.TryEmbed(request.Path, syncedText));
    }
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
