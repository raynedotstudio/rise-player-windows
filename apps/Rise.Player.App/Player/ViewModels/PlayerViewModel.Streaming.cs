using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class PlayerViewModel
{
    private void CancelCollectionResolution()
    {
        var previous = collectionResolutionCts;
        collectionResolutionCts = null;
        if (previous is null) return;
        try { previous.Cancel(); } catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    // Expands a music service link (Apple Music, Spotify) into playable tracks and plays them from the first.
    private Task OpenCollectionAsync(string url) => PlayTracksAsync(0, async token =>
    {
        var collection = await streaming.ResolveCollectionAsync(url, token);
        if (!token.IsCancellationRequested && (collection.Error is not null || collection.Tracks.Count == 0))
            Error = collection.Error ?? "No playable tracks were found for this link.";
        return collection.Error is null ? collection.Tracks : Array.Empty<MusicTrack>();
    });

    public Task OpenRemoteTracksAsync(IReadOnlyList<MusicTrack> tracks, int startIndex) =>
        tracks.Count == 0 ? Task.CompletedTask : PlayTracksAsync(startIndex, _ => Task.FromResult(tracks));

    // Playback starts as soon as one track resolves: the one asked for, or else the first that plays. The remaining
    // tracks are resolved in the background and join the queue as they become ready, so the next track is usable
    // quickly and playback is never starved by parallel searches.
    private async Task PlayTracksAsync(int startIndex, Func<CancellationToken, Task<IReadOnlyList<MusicTrack>>> getTracks)
    {
        if (disposed) return;
        CancelCollectionResolution();
        if (!PlayerSettingsStore.Instance.StreamingEnabled)
        {
            Error = Strings.Get("Vm_Streaming_Disabled.Text");
            return;
        }
        var cts = new CancellationTokenSource();
        collectionResolutionCts = cts;
        var token = cts.Token;
        var version = currentOpenVersion;
        var opened = false;
        var expanding = false;
        IsBusy = true;
        try
        {
            var tracks = await getTracks(token);
            if (disposed || token.IsCancellationRequested || tracks.Count == 0) return;

            var firstIndex = Math.Clamp(startIndex, 0, tracks.Count - 1);
            var firstPath = await ResolvePlayableSafeAsync(tracks[firstIndex], token);
            for (var i = 0; i < tracks.Count && firstPath is null; i++)
            {
                if (disposed || token.IsCancellationRequested) return;
                if (i == startIndex) continue;
                firstPath = await ResolvePlayableSafeAsync(tracks[i], token);
                firstIndex = i;
            }
            if (disposed || token.IsCancellationRequested) return;
            if (firstPath is null)
            {
                Error = tracks is [{ IsVideo: true }] ? MusicVideoUnavailableMessage() : "No playable tracks were found.";
                return;
            }

            RegisterResolvedTrack(tracks[firstIndex], firstPath);
            // Songs swapped in an earlier queue say nothing about this one.
            queueSubstitutions.Clear();
            folderScanVersion++;
            queue.Replace(new[] { firstPath }, 0);
            ApplyQueueReplacement();
            opened = true;
            await OpenCurrentAsync();
            if (disposed || token.IsCancellationRequested || tracks.Count == 1) return;
            expanding = true;
            _ = ExpandCollectionQueueAsync(tracks, firstIndex, firstPath, cts);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report(ex); }
        finally
        {
            var current = ReferenceEquals(collectionResolutionCts, cts);
            if (!expanding && current)
            {
                collectionResolutionCts = null;
                cts.Dispose();
            }
            // Opening the song ends the busy state itself. Before that it is this request's to end, unless a newer
            // request or song has taken it over.
            if (!opened && collectionResolutionCts is null && version == currentOpenVersion) IsBusy = false;
            if (!expanding && current) ExtendQueueIfRunningOut();
        }
    }

    // Resolves the remaining tracks sequentially, starting with the one after the current track so Next lights up first.
    private async Task ExpandCollectionQueueAsync(IReadOnlyList<MusicTrack> tracks, int firstIndex, string firstPath, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var resolved = new Dictionary<int, string> { [firstIndex] = firstPath };
        IReadOnlyList<string> lastApplied = new[] { firstPath };
        var order = new List<int>(tracks.Count - 1);
        for (var i = firstIndex + 1; i < tracks.Count; i++) order.Add(i);
        for (var i = 0; i < firstIndex; i++) order.Add(i);
        try
        {
            const int BatchSize = 3;
            for (var offset = 0; offset < order.Count; offset += BatchSize)
            {
                if (disposed || token.IsCancellationRequested || !PlayerSettingsStore.Instance.StreamingEnabled) return;
                var batch = order.Skip(offset).Take(BatchSize).ToArray();
                var paths = await Task.WhenAll(batch.Select(i => ResolvePlayableSafeAsync(tracks[i], token)));
                if (disposed || token.IsCancellationRequested) return;

                for (var b = 0; b < batch.Length; b++)
                {
                    var index = batch[b];
                    var path = paths[b];
                    // A song swapped for another source since (see PlayFallbackAsync) is still the queue this built.
                    lastApplied = lastApplied.Select(Substitute).ToArray();
                    if (queue.Count != lastApplied.Count || !queue.Files.SequenceEqual(lastApplied, StringComparer.OrdinalIgnoreCase)) return;
                    if (path is null) continue;

                    RegisterResolvedTrack(tracks[index], path);
                    StreamResolver.Preload(path);
                    var previousMax = resolved.Keys.DefaultIfEmpty(-1).Max();
                    resolved[index] = path;

                    var orderedPaths = resolved.OrderBy(pair => pair.Key).Select(pair => Substitute(pair.Value)).ToList();
                    if (!IsShuffling && index > previousMax &&
                        queue.Files.SequenceEqual(lastApplied, StringComparer.OrdinalIgnoreCase))
                    {
                        queue.Append(new[] { path });
                        lastApplied = queue.Files.ToArray();
                        AppendQueueItems(queue.Count - 1);
                        NotifyNavigation();
                        UpdateNextPath();
                        continue;
                    }

                    var current = queue.Current;
                    var currentIndex = orderedPaths.FindIndex(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase));
                    if (currentIndex < 0) currentIndex = Math.Max(0, orderedPaths.FindIndex(p => string.Equals(p, Substitute(firstPath), StringComparison.OrdinalIgnoreCase)));
                    if (queue.Replace(orderedPaths, currentIndex))
                    {
                        lastApplied = orderedPaths;
                        ApplyQueueReplacement();
                        SyncCurrentQueueItem();
                        NotifyNavigation();
                        UpdateNextPath();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            if (ReferenceEquals(collectionResolutionCts, cts)) collectionResolutionCts = null;
            cts.Dispose();
        }
    }

    // One failed track never blocks the rest of an album or artist queue from being added.
    private async Task<string?> ResolvePlayableSafeAsync(MusicTrack track, CancellationToken token)
    {
        try
        {
            return await streaming.ResolvePlayableUrlAsync(track, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return string.IsNullOrWhiteSpace(track.PreviewUrl) ? null : track.PreviewUrl;
        }
    }

    private void RegisterResolvedTrack(MusicTrack track, string path)
    {
        // The library already knows its own songs.
        if (track.LibraryPath is not null) return;
        streaming.Register(path, new RemoteTrackInfo(track.Title, track.Artist, track.Album, track.ArtworkUrl)
        {
            // A music video that could only be given as its service's short preview is marked, so playing it says so.
            IsVideoPreview = track.IsVideo && path == track.PreviewUrl,
            Duration = track.Duration,
        });
    }

    // Why a music video has nothing to play: no yt-dlp to play it from YouTube with, or no upload of it found there.
    private string MusicVideoUnavailableMessage() =>
        Strings.Get(streaming.IsYouTubeResolverAvailable ? "Vm_MusicVideo_Unavailable.Text" : "Vm_MusicVideo_NeedsYtDlp.Text");

    public Task OpenShuffledAsync(IEnumerable<string> paths)
    {
        if (disposed) return Task.CompletedTask;
        IsShuffling = true;
        return OpenAsync(paths, scanFolder: false);
    }

    private async Task ScanFolderInBackgroundAsync(string targetFile, int scanToken)
    {
        var dir = Path.GetDirectoryName(targetFile);
        if (string.IsNullOrWhiteSpace(dir)) return;

        var folderFiles = await Task.Run(() =>
        {
            try
            {
                return Directory.EnumerateFiles(dir)
                    .Where(MediaFormats.IsSupported)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Append("crash.log", $"Folder scan failed for {dir}: {ex}");
                return Array.Empty<string>();
            }
        });

        if (disposed || scanToken != folderScanVersion || folderFiles.Length <= 1) return;
        if (queue.Count != 1 || !string.Equals(queue.Files[0], targetFile, StringComparison.OrdinalIgnoreCase)) return;

        var foundIndex = Array.FindIndex(folderFiles, p => string.Equals(p, targetFile, StringComparison.OrdinalIgnoreCase));
        if (foundIndex < 0) return;

        queue.Replace(folderFiles, foundIndex);
        queue.RefreshShuffleAfterChange(IsShuffling);
        RebuildQueueItems();
        NotifyNavigation();
    }

    private async Task OpenCurrentAsync()
    {
        IsBusy = true;
        Error = "";
        ShowProperties = false;
        var path = queue.Current;
        var openVersion = ++currentOpenVersion;
        string? fallbackPath = null;
        var fallbackReason = "";
        if (!PlayerSettingsStore.Instance.StreamingEnabled && MediaSource.IsOnline(path))
        {
            HasMedia = false;
            Properties = null;
            Error = Strings.Get("Vm_Streaming_Disabled.Text");
            SyncCurrentQueueItem();
            NotifyNavigation();
            IsBusy = false;
            return;
        }
        if (MediaSource.IsYouTube(path) && !streaming.IsYouTubeResolverAvailable)
        {
            HasMedia = false;
            Properties = null;
            Error = Strings.Get("Vm_YtDlp_Missing.Text");
            SyncCurrentQueueItem();
            NotifyNavigation();
            IsBusy = false;
            return;
        }
        try
        {
            await UsePlaybackForAsync(path);
            Task<byte[]?>? artworkTask = null;
            if (MediaSource.IsStream(path))
            {
                if (streaming.TryGet(path, out _))
                    artworkTask = GetArtworkSafeAsync(path);
                // A station's player says which song is on; its link only names the station.
                else if (!AppleMusicTrackUri.TryGetStationId(path, out _))
                    StartStreamMetadataResolution(path, openVersion);
            }
            var eqTask = CanUseAdvanced ? Task.Run(EqualiserBridge.ReadState) : null;
            var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var props = playback is IVisualisationPlaybackService visualPlayback
                ? await visualPlayback.OpenAsync(path, EffectiveVisualisation)
                : await playback.OpenAsync(path);
            PerfLog.Measure($"open {(MediaSource.IsYouTubeMusic(path) ? "youtube music" : MediaSource.IsStream(path) ? "stream" : "local")}", openStarted);
            if (disposed || openVersion != currentOpenVersion) return;
            // A station was queued under its own name; what is shown is the song it starts with.
            if (playback is IContinuousPlayback { NowPlaying: { } song } && song.Path == path)
            {
                var info = new RemoteTrackInfo(song.Title, song.Artist, song.Album, song.ArtworkUrl);
                if (streaming.TryGet(path, out var station)) info = info.FilledFrom(station);
                streaming.Register(path, info);
                artworkTask = GetArtworkSafeAsync(path);
                foreach (var item in QueueItems.Where(item => item.Path == path))
                    item.UpdateMetadata(info.Title, info.Artist, info.Album, null);
            }
            if (streaming.TryGet(path, out var remote))
            {
                props = props with { Title = remote.Title, Artist = remote.Artist, Album = remote.Album };
                artworkTask ??= GetArtworkSafeAsync(path);
                // Said as the clip starts playing, not when it was queued, or it would seem to cut off unexplained.
                if (remote.IsVideoPreview)
                    ShowStatusNotice(Strings.Get(streaming.IsYouTubeResolverAvailable ? "Vm_MusicVideo_Preview.Text" : "Vm_MusicVideo_PreviewNeedsYtDlp.Text"));
            }
            if (artworkTask is not null)
                _ = ApplyDeferredArtworkAsync(path, openVersion, artworkTask);
            Properties = props;
            HasMedia = true;
            var recordedProps = Properties;
            // The list is read again once the item is in it.
            _ = Task.Run(() =>
            {
                RecentlyPlayedStore.Record(recordedProps);
                dispatcher.Enqueue(() => { if (!disposed) RefreshRecentlyPlayed(); });
            });
            if (!string.IsNullOrEmpty(Properties.ArtworkError)) Error = Properties.ArtworkError;
            OfferOrResume(path);
            CanSetVolume = playback.CanSetVolume;
            if (CanSetVolume) ApplyVolumeBoost();
            if (CanSetVolume) playback.Volume = Volume;
            ApplySubtitleStyle();
            if (CanUseAdvanced && eqTask is not null)
            {
                // The equaliser state file is read in parallel with open; only the profile is applied here.
                var advanced = (IAdvancedPlaybackService)playback;
                var repeatOne = RepeatMode == RepeatMode.One;
                var eqState = await eqTask;
                lastEqualiserRevision = eqState.Revision;
                if (Enum.TryParse<SoundProfile>(eqState.Profile, out var syncedProfile) && Enum.IsDefined(syncedProfile))
                    SoundProfile = syncedProfile;
                var filter = EqualiserBridge.BuildMpvFilter(eqState);
                await Task.Run(() =>
                {
                    advanced.WriteProperty("af", filter);
                    advanced.WriteProperty("loop-file", repeatOne ? "inf" : "no");
                });
            }
            BroadcastCurrentMediaToExtensions();
            ExtendQueueIfRunningOut();
        }
        catch (OperationCanceledException) when (openVersion != currentOpenVersion || disposed)
        {
            // Superseded by a newer track selection or shutdown.
        }
        catch (StreamingPlaybackUnavailableException ex) when (!disposed && openVersion == currentOpenVersion)
        {
            // The service cannot play full songs here at all; the same song is played from another source instead.
            HasMedia = false;
            Properties = null;
            fallbackReason = ex.Message;
            fallbackPath = await ResolveFallbackSafeAsync(path);
            if (fallbackPath is null) Report(ex);
        }
        catch (Exception ex) when (disposed || openVersion != currentOpenVersion)
        {
            // It failed after another track took its place, whose state it must not touch.
            Debug.WriteLine(ex);
        }
        catch (Exception ex)
        {
            HasMedia = false;
            Properties = null;
            Report(ex);
        }
        if (disposed || openVersion != currentOpenVersion) return;

        IsBusy = false;
        SyncCurrentQueueItem();
        NotifyNavigation();
        UpdateNextPath();
        Refresh();
        if (HasMedia && !IsPlaying)
        {
            await GuardAsync(playback.TogglePauseAsync);
            Refresh();
        }
        if (fallbackPath is not null && !disposed && openVersion == currentOpenVersion &&
            string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase))
            await PlayFallbackAsync(path, fallbackPath, fallbackReason);
    }

    // Songs swapped in the queue for another source, by the path they replaced.
    private readonly Dictionary<string, string> queueSubstitutions = new(StringComparer.OrdinalIgnoreCase);

    private string Substitute(string path) => queueSubstitutions.TryGetValue(path, out var replacement) ? replacement : path;

    private async Task<string?> ResolveFallbackSafeAsync(string path)
    {
        try
        {
            return await streaming.ResolveFallbackUrlAsync(path);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    // Puts the other source in the song's place in the queue, so it keeps its place and its details, then plays it.
    private async Task PlayFallbackAsync(string path, string fallbackPath, string reason)
    {
        AppLog.Append("streaming.log", $"Playing a song from another source: {reason}");
        if (streaming.TryGet(path, out var info)) streaming.Register(fallbackPath, info);
        queueSubstitutions[path] = fallbackPath;
        var files = queue.Files.Select(Substitute).ToArray();
        if (queue.Replace(files, queue.Index)) ApplyQueueReplacement();
        ShowStatusNotice($"{reason} Playing this song from another source.");
        await OpenCurrentAsync();
    }

    private async Task ApplyDeferredArtworkAsync(string path, int openVersion, Task<byte[]?> artworkTask)
    {
        var art = await artworkTask;
        if (disposed || openVersion != currentOpenVersion || art is not { Length: > 0 }) return;
        dispatcher.Enqueue(() => ApplyResolvedStreamArtwork(path, art, openVersion));
    }

    // Stream metadata and artwork load after playback has started, so an online link never waits on metadata.
    private void StartStreamMetadataResolution(string path, int openVersion) => _ = LoadStreamMetadataAsync(path, openVersion);

    private async Task LoadStreamMetadataAsync(string path, int openVersion)
    {
        try
        {
            var info = await streaming.GetMetadataAsync(path);
            if (info is null || disposed) return;
            streaming.Register(path, info);
            dispatcher.Enqueue(() => ApplyResolvedStreamMetadata(path, info, openVersion));
            var artwork = await GetArtworkSafeAsync(path);
            if (artwork is { Length: > 0 } && !disposed)
                dispatcher.Enqueue(() => ApplyResolvedStreamArtwork(path, artwork, openVersion));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void ApplyResolvedStreamMetadata(string path, RemoteTrackInfo info, int openVersion)
    {
        if (disposed || openVersion != currentOpenVersion || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
            item.UpdateMetadata(info.Title, info.Artist, info.Album, null);
        if (Properties is null) return;
        var updated = Properties with { Title = info.Title, Artist = info.Artist, Album = info.Album };
        if (streaming.GetCachedArtwork(path) is { Length: > 0 } art) updated = updated with { AlbumArt = art };
        Properties = updated;
    }

    private void ApplyResolvedStreamArtwork(string path, byte[] artwork, int openVersion)
    {
        if (disposed || openVersion != currentOpenVersion || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
            item.UpdateMetadata(item.Title, item.Artist, item.Album, artwork);
        if (Properties is not null) Properties = Properties with { AlbumArt = artwork };
    }

    // A station has moved on to another song: it is shown, and told to extensions (lyrics), as the current track.
    private void OnNowPlayingChanged(object? sender, NowPlayingChange change) => dispatcher.Enqueue(() =>
    {
        if (disposed || !ReferenceEquals(sender, playback) ||
            !string.Equals(queue.Current, change.Path, StringComparison.OrdinalIgnoreCase)) return;
        // A break between songs has no name, so what is shown stays.
        if (string.IsNullOrWhiteSpace(change.Title)) return;
        var info = new RemoteTrackInfo(change.Title, change.Artist, change.Album, change.ArtworkUrl);
        streaming.Register(change.Path, info);
        var openVersion = currentOpenVersion;
        ApplyResolvedStreamMetadata(change.Path, info, openVersion);
        _ = ApplyDeferredArtworkAsync(change.Path, openVersion, GetArtworkSafeAsync(change.Path));
        if (Properties is not null) BroadcastCurrentMediaToExtensions();
    });

    private async Task<byte[]?> GetArtworkSafeAsync(string path)
    {
        try { return await streaming.GetArtworkAsync(path); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

}
