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
using Rise.Library.Native;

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

            string? firstPath = null;
            var firstIndex = 0;
            foreach (var place in PlaybackPlan.Tries(startIndex, tracks.Count))
            {
                firstIndex = place;
                firstPath = await ResolvePlayableSafeAsync(tracks[place], token);
                if (disposed || token.IsCancellationRequested) return;
                if (firstPath is not null) break;
            }
            if (firstPath is null)
            {
                Error = tracks is [{ IsVideo: true }] ? MusicVideoUnavailableMessage() : "No playable tracks were found.";
                return;
            }

            RegisterResolvedTrack(tracks[firstIndex], firstPath);
            folderScanVersion++;
            var others = queue.BeginGathering(firstPath, firstIndex, tracks.Count);
            ApplyQueueReplacement();
            opened = true;
            await OpenCurrentAsync();
            if (disposed || token.IsCancellationRequested || tracks.Count == 1) return;
            expanding = true;
            _ = ExpandCollectionQueueAsync(tracks, others, cts);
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

    // Resolves the remaining tracks a few at a time, in the order the queue gives, so Next lights up first.
    private async Task ExpandCollectionQueueAsync(IReadOnlyList<MusicTrack> tracks, int[] places, CancellationTokenSource cts)
    {
        const int BatchSize = 3;
        var token = cts.Token;
        try
        {
            foreach (var batch in places.Chunk(BatchSize))
            {
                if (disposed || token.IsCancellationRequested || !PlayerSettingsStore.Instance.StreamingEnabled) return;
                var paths = await Task.WhenAll(batch.Select(place => ResolvePlayableSafeAsync(tracks[place], token)));
                if (disposed || token.IsCancellationRequested) return;

                foreach (var (place, path) in batch.Zip(paths))
                {
                    if (path is not null) RegisterResolvedTrack(tracks[place], path);
                    var gathered = queue.Gather(place, path, IsShuffling);
                    if (gathered == QueueGathered.Over) return;
                    if (path is null || gathered == QueueGathered.Nothing) continue;

                    _ = streaming.PreparePlaybackAsync(path);
                    if (gathered == QueueGathered.Appended)
                    {
                        AppendQueueItems(queue.Count - 1);
                    }
                    else
                    {
                        ApplyQueueReplacement();
                        SyncCurrentQueueItem();
                    }
                    NotifyNavigation();
                    UpdateNextPath();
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
        var folderFiles = await Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(dir)) return Array.Empty<string>();
            try
            {
                return MediaFormats.FilesIn(dir);
            }
            catch (RiseCoreException ex)
            {
                AppLog.Append("crash.log", $"Folder scan failed for {dir}: {ex}");
                return Array.Empty<string>();
            }
        });

        if (disposed || scanToken != folderScanVersion) return;
        if (!queue.FillFromFolder(targetFile, folderFiles, IsShuffling))
        {
            // It really is alone, and one song cannot shuffle.
            if (!queue.HasMultiple) IsShuffling = false;
            return;
        }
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
        if (PlaybackPlan.Obstacle(path, PlayerSettingsStore.Instance.StreamingEnabled, streaming.IsYouTubeResolverAvailable) is { } obstacle)
        {
            HasMedia = false;
            Properties = null;
            Error = MediaSource.Describe(obstacle);
            SyncCurrentQueueItem();
            NotifyNavigation();
            IsBusy = false;
            return;
        }
        try
        {
            var switching = UsePlaybackForAsync(path);
            ShowOpening(path);
            await switching;
            Task<byte[]?>? artworkTask = null;
            if (MediaSource.IsStream(path))
            {
                if (streaming.Find(path) is not null)
                {
                    artworkTask = GetArtworkSafeAsync(path);
                    _ = ApplyDeferredArtworkAsync(path, openVersion, artworkTask);
                }
                // A station's player says which song is on; its link only names the station.
                else if (!AppleMusicTrackUri.TryGetStationId(path, out _))
                    StartStreamMetadataResolution(path, openVersion);
            }
            else if (streaming.Find(path) is not null || MediaSource.IsSpotify(path))
            {
                // Apple Music's and Spotify's songs: the cover comes long before the player has started them.
                artworkTask = GetArtworkSafeAsync(path);
                _ = ApplyDeferredArtworkAsync(path, openVersion, artworkTask);
            }
            var eqTask = CanUseAdvanced ? Task.Run(EqualiserBridge.ReadState) : null;
            var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var props = playback is IVisualisationPlaybackService visualPlayback
                ? await visualPlayback.OpenAsync(path, EffectiveVisualisation)
                : await playback.OpenAsync(path);
            PerfLog.Measure($"open {(MediaSource.IsYouTubeMusic(path) ? "youtube music" : MediaSource.IsStream(path) ? "stream" : "local")}", openStarted);
            if (disposed || openVersion != currentOpenVersion) return;
            // Recently played has a station under its own name, whatever song is on.
            var playedAs = streaming.Find(path);
            // A station was queued under its own name; what is shown is the song it starts with.
            if (playback is IContinuousPlayback { NowPlaying: { } song } && song.Path == path)
            {
                var info = new RemoteTrackInfo(song.Title, song.Artist, song.Album, song.ArtworkUrl);
                if (streaming.Find(path) is { } station) info = info.FilledFrom(station);
                streaming.Register(path, info);
                artworkTask = GetArtworkSafeAsync(path);
                foreach (var item in QueueItems.Where(item => item.Path == path))
                {
                    item.UpdateMetadata(info.Title, info.Artist, info.Album, null);
                    item.CoverAddress = AddressOf(info.ArtworkUrl);
                }
            }
            if (streaming.Find(path) is { } remote)
            {
                props = props with { Title = remote.Title, Artist = remote.Artist, Album = remote.Album };
                artworkTask ??= GetArtworkSafeAsync(path);
                // Said as the clip starts playing, not when it was queued, or it would seem to cut off unexplained.
                if (remote.IsVideoPreview)
                    ShowStatusNotice(Strings.Get(streaming.IsYouTubeResolverAvailable ? "Vm_MusicVideo_Preview.Text" : "Vm_MusicVideo_PreviewNeedsYtDlp.Text"));
            }
            if (artworkTask is not null)
                _ = ApplyDeferredArtworkAsync(path, openVersion, artworkTask);
            // The cover that was shown while the song opened stays.
            if (props.AlbumArt is null && Properties is { AlbumArt: { Length: > 0 } shown } opening && opening.Path == path)
                props = props with { AlbumArt = shown };
            Properties = props;
            HasMedia = true;
            var recordedProps = Properties;
            // The list is read again once the item is in it.
            _ = Task.Run(() =>
            {
                RecordPlayed(recordedProps, playedAs);
                dispatcher.Enqueue(() =>
                {
                    if (disposed) return;
                    RefreshRecentlyPlayed();
                    // Its details may have come while it was being recorded.
                    if (playedAs is null) NameRecentlyPlayed(path);
                });
            });
            if (!string.IsNullOrEmpty(Properties.ArtworkError)) Error = Properties.ArtworkError;
            OfferOrResume(path);
            CanSetVolume = playback.CanSetVolume;
            if (CanSetVolume) ApplyVolumeBoost();
            if (CanSetVolume) playback.Volume = volume;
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
                var filter = eqState.Filter;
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
            // The service cannot play full songs here at all; the same song is played from another source instead. It
            // stays on screen while that is found.
            fallbackReason = ex.Message;
            fallbackPath = await ResolveFallbackSafeAsync(path);
            if (fallbackPath is null && !disposed && openVersion == currentOpenVersion)
            {
                HasMedia = false;
                Properties = null;
                Report(ex);
            }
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
        VideoPoster = null;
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

    /// <summary>The picture of a video that is opening. Null once it has been opened.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial Uri? VideoPoster { get; set; }

    // Shows what is opening before the player has it, as a stream takes seconds to start: its title and cover, or a
    // video's thumbnail, in place of the last item's.
    private void ShowOpening(string path)
    {
        VideoPoster = null;
        // Opened again, such as on repeat.
        if (HasMedia && string.Equals(Properties?.Path, path, StringComparison.OrdinalIgnoreCase)) return;
        if (DetailsBeforeOpening(path) is not { } opening) return;
        Properties = opening;
        HasMedia = true;
        Position = 0;
        lastFormattedPosSec = -1;
        CurrentTimeText = LeftTimeText = PlaybackTiming.FormatTime(0);
        var length = streaming.Find(path)?.Duration ?? TimeSpan.Zero;
        Duration = Math.Max(1, length.TotalMilliseconds);
        TotalTimeText = PlaybackTiming.FormatTime((long)length.TotalMilliseconds);
        RemainingTimeText = "-" + TotalTimeText;
        if (opening.IsVideo) _ = ShowPosterAsync(path, currentOpenVersion);
    }

    // Null for what opens at once, or says itself what it is.
    private MediaProperties? DetailsBeforeOpening(string path)
    {
        if (MediaSource.IsDisc(path)) return null;
        var isOnline = MediaSource.IsOnline(path);
        if (streaming.Find(path) is { } remote)
        {
            return new MediaProperties(path, remote.Title, remote.Artist, remote.Album, 0, "")
            {
                IsStream = isOnline,
                IsVideo = LooksLikeVideo(path),
                AlbumArt = streaming.GetCachedArtwork(path),
            };
        }
        if (isOnline) return new MediaProperties(path, MediaSource.DisplayName(path), "", "", 0, "") { IsStream = true, IsVideo = LooksLikeVideo(path) };
        if (PlaybackPlan.ItemOf(path).IsVideo) return new MediaProperties(path, MediaSource.DisplayName(path), "", "", 0, "") { IsVideo = true };
        return MediaTagReader.TryGetCached(path, out var tags)
            ? new MediaProperties(path, tags.Title, tags.Artist, tags.Album, 0, "") { AlbumArt = tags.Artwork }
            : null;
    }

    // Only opening another kind of stream tells whether it has a picture.
    private static bool LooksLikeVideo(string path) => MediaSource.IsYouTube(path) && !MediaSource.IsYouTubeMusic(path);

    private async Task ShowPosterAsync(string path, int openVersion)
    {
        var poster = MediaSource.IsOnline(path)
            ? Uri.TryCreate(streaming.Find(path)?.ArtworkUrl, UriKind.Absolute, out var url) ? url : null
            : await VideoThumbnailArtwork.LoadAsync(path, PlayerSettingsStore.Instance.CacheVideoThumbnails);
        if (poster is null) return;
        dispatcher.Enqueue(() =>
        {
            if (!disposed && IsBusy && openVersion == currentOpenVersion) VideoPoster = poster;
        });
    }

    private async Task<string?> ResolveFallbackSafeAsync(string path)
    {
        try
        {
            return await streaming.ResolveFallbackUrlAsync(path);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    // Puts the other source in the song's place in the queue, so it keeps its place and its details, then plays it.
    private async Task PlayFallbackAsync(string path, string fallbackPath, string reason)
    {
        AppLog.Append("streaming.log", $"Playing a song from another source: {reason}");
        if (streaming.Find(path) is { } info) streaming.Register(fallbackPath, info);
        queue.ReplaceSong(path, fallbackPath);
        ApplyQueueReplacement();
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
            dispatcher.Enqueue(() =>
            {
                ApplyResolvedStreamMetadata(path, info, openVersion);
                NameRecentlyPlayed(path);
            });
            var artwork = await GetArtworkSafeAsync(path);
            if (artwork is { Length: > 0 } && !disposed)
                dispatcher.Enqueue(() => ApplyResolvedStreamArtwork(path, artwork, openVersion));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private static void RecordPlayed(MediaProperties played, RemoteTrackInfo? info) => RecentlyPlayedStore.Record(
        info is null ? played : played with { Title = info.Title, Artist = info.Artist, Album = info.Album }, info?.ArtworkUrl);

    // A link is recorded as it starts to play, before it is known what it is called.
    private void NameRecentlyPlayed(string path)
    {
        if (disposed || AppleMusicTrackUri.TryGetStationId(path, out _) || streaming.Find(path) is not { } info ||
            RecentlyPlayed.FirstOrDefault(item => item.Path == path) is not { } recent) return;
        RecentlyPlayedStore.Update(recent with { Title = info.Title, Artist = info.Artist, Album = info.Album, ArtworkUrl = info.ArtworkUrl });
        RefreshRecentlyPlayed();
    }

    private void ApplyResolvedStreamMetadata(string path, RemoteTrackInfo info, int openVersion)
    {
        if (disposed || openVersion != currentOpenVersion || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
        {
            item.UpdateMetadata(info.Title, info.Artist, info.Album, null);
            item.CoverAddress = AddressOf(info.ArtworkUrl);
        }
        if (Properties is null || Properties.Path != path) return;
        var updated = Properties with { Title = info.Title, Artist = info.Artist, Album = info.Album };
        if (streaming.GetCachedArtwork(path) is { Length: > 0 } art) updated = updated with { AlbumArt = art };
        Properties = updated;
    }

    private void ApplyResolvedStreamArtwork(string path, byte[] artwork, int openVersion)
    {
        if (disposed || openVersion != currentOpenVersion || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
            item.UpdateMetadata(item.Title, item.Artist, item.Album, artwork);
        if (Properties is { } shown && shown.Path == path) Properties = shown with { AlbumArt = artwork };
        if (VideoPoster is null && IsBusy && Properties is { IsVideo: true }) _ = ShowPosterAsync(path, openVersion);
    }

    // Another of Spotify's apps has put a song on: it is opened as though it had been picked here, and goes on as it is.
    private void OnSongSentHere(object? sender, SentSong sent) => dispatcher.Enqueue(() =>
    {
        if (disposed) return;
        if (IsBusy)
        {
            // Someone who skips through songs on the phone is faster than songs open here.
            sentWhileBusy = sent;
            return;
        }
        // What the listener plays here from elsewhere is not taken away by a phone that plays something.
        if (sent.IsElsewhere && HasMedia && !IsOnSpotify) return;
        _ = OpenSentAsync(sent.Song.Path);
    });

    // A song of the queue is gone on to in it. Only another one takes the queue's place.
    private Task OpenSentAsync(string path)
    {
        var paths = QueueItems;
        var place = IsOpen(path) ? queue.Index : -1;
        // The next time it comes, for one that is in there more than once.
        for (var i = 1; place < 0 && i <= paths.Count; i++)
        {
            var item = paths[(Math.Max(queue.Index, 0) + i) % paths.Count];
            if (string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) place = item.Index;
        }
        if (place < 0) return OpenWithSpotifyQueueAsync(path);
        sentVersion++;
        takesSpotifyQueue = false;
        LastNavigationDirection = place < queue.Index ? -1 : 1;
        queue.JumpTo(place, IsShuffling);
        return OpenCurrentAsync();
    }

    // The queue is about to be Spotify's, so nothing is added to it or sent meanwhile.
    private bool takesSpotifyQueue;
    private int sentVersion;

    private async Task OpenWithSpotifyQueueAsync(string path)
    {
        var version = ++sentVersion;
        takesSpotifyQueue = true;
        try
        {
            await OpenAsync([path], scanFolder: false);
            if (!disposed && IsOpen(path)) await TakeSpotifyQueueAsync();
        }
        finally
        {
            // Unless another song was sent after it.
            if (version == sentVersion) takesSpotifyQueue = false;
        }
        if (disposed || takesSpotifyQueue || queue.Count == 0) return;
        UpdateNextPath();
        ExtendQueueIfRunningOut();
    }

    private bool IsOpen(string path) => queue.Count > 0 && string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase);

    // What comes after the open song becomes what Spotify has after it.
    private async Task TakeSpotifyQueueAsync()
    {
        var path = queue.Current;
        if (await StreamingShell.Client.SpotifyQueueAsync(path) is not { } theirs || disposed || !IsOpen(path)) return;
        var order = QueueOrder();
        var at = Array.IndexOf(order, queue.Index);
        if (at < 0) return;
        var ours = order.Skip(at + 1).Select(i => queue.Files[i]).ToArray();
        // Spotify only has the start of a long queue, and none of another service's songs.
        var shared = ours.TakeWhile(MediaSource.IsSpotify).Take(LongestSpotifyQueue).Count();
        if (ours.Take(shared).SequenceEqual(theirs)) return;
        IsShuffling = false;
        queue.Replace([.. order.Take(at + 1).Select(i => queue.Files[i]), .. theirs, .. ours.Skip(shared)], at);
        ShowQueueEdit();
        _ = NameQueueAsync(theirs);
    }

    private const int LongestSpotifyQueue = 50;

    // Spotify only gives the songs' ids.
    private async Task NameQueueAsync(string[] paths)
    {
        foreach (var path in paths.Where(path => streaming.Find(path) is null).Distinct())
        {
            RemoteTrackInfo? info;
            try { info = await StreamingShell.Client.SpotifyDetailsAsync(path); }
            catch (UnauthorizedAccessException) { return; }
            if (disposed) return;
            if (info is null) continue;
            var items = QueueItems.Where(item => item.Path == path).ToArray();
            // The queue is another one by now.
            if (items.Length == 0) return;
            foreach (var item in items)
            {
                item.UpdateMetadata(info.Title, info.Artist, info.Album, null);
                item.CoverAddress = AddressOf(info.ArtworkUrl);
            }
        }
    }

    // Spotify's own apps show the same queue, and another device goes on with it.
    private void GiveSpotifyQueue(string? next)
    {
        if (!IsOnSpotify || takesSpotifyQueue) return;
        var order = QueueOrder();
        var songs = order.SkipWhile(i => i != queue.Index).Skip(1).Select(i => queue.Files[i]).TakeWhile(MediaSource.IsSpotify).ToArray();
        // On repeat, or before the queue ends, something else comes next.
        if (songs.FirstOrDefault() != next) songs = next is not null && next != queue.Current && MediaSource.IsSpotify(next) ? [next] : [];
        StreamingShell.Client.SetSpotifyQueue(songs);
    }

    private void OnSpotifyQueueChanged(object? sender, EventArgs e) => dispatcher.Enqueue(() =>
    {
        if (!disposed && !takesSpotifyQueue && !IsBusy && IsOnSpotify) Run(TakeSpotifyQueueAsync);
    });

    private SentSong? sentWhileBusy;

    partial void OnIsBusyChanged(bool value)
    {
        if (value || sentWhileBusy is not { } sent) return;
        sentWhileBusy = null;
        OnSongSentHere(this, sent);
    }

    /// <summary>Whether the open song is Spotify's, which can play on any of the listener's devices.</summary>
    public bool IsOnSpotify => HasMedia && queue.Count > 0 && queue.Current is { } path && MediaSource.IsSpotify(path);

    private SpotifyDevice? otherDevice;

    /// <summary>The device that plays the open song, when that is not this computer.</summary>
    public string? OtherDevice => IsOnSpotify ? otherDevice?.Name : null;

    /// <summary>The kind of device that plays the open Spotify song.</summary>
    public string DeviceGlyph => Controls.AudioPanel.GlyphOf(otherDevice);

    /// <summary>Where the song plays, to go after its artist. Empty when that is here.</summary>
    public string OtherDeviceSuffix => OtherDevice is null ? "" : "  \u2022  " + PlayingOn;

    /// <summary>Which other device plays the open song. Empty when that is here.</summary>
    public string PlayingOn => OtherDevice is { } name ? Strings.Format("Devices_PlayingOn.Text", name) : "";

    /// <summary>False for a device whose volume can only be changed on itself, as iPhones are.</summary>
    public bool CanChangeVolume => OtherDevice is null ? CanSetVolume : otherDevice?.Volume is not null;

    private bool IsSilent => OtherDevice is null ? IsMuted : otherDevice?.Volume == 0;

    private int volumeBeforeMute = 50;

    // The other device has a volume of its own, which is not kept as the app's.
    private void SetOtherVolume(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (otherDevice is not { Volume: { } before } device || before == value) return;
        if (value == 0) volumeBeforeMute = before;
        otherDevice = device with { Volume = value };
        StreamingShell.Client.SetSpotifyVolume(value);
        NotifyVolume();
    }

    private void NotifyVolume()
    {
        OnPropertyChanged(nameof(Volume));
        OnPropertyChanged(nameof(MuteText));
        OnPropertyChanged(nameof(MuteGlyph));
    }

    private string notifiedDevice = "";

    private void NotifyDevice()
    {
        if (notifiedDevice == PlayingOn) return;
        notifiedDevice = PlayingOn;
        OnPropertyChanged(nameof(OtherDevice));
        OnPropertyChanged(nameof(DeviceGlyph));
        OnPropertyChanged(nameof(PlayingOn));
        OnPropertyChanged(nameof(OtherDeviceSuffix));
        OnPropertyChanged(nameof(CanChangeVolume));
        OnPropertyChanged(nameof(MaxVolume));
        NotifyVolume();
    }

    private void OnSpotifyDevicesChanged(object? sender, EventArgs e) => dispatcher.Enqueue(() =>
    {
        if (disposed) return;
        otherDevice = StreamingShell.Client.SpotifyDevices.FirstOrDefault(device => device is { IsActive: true, IsHere: false });
        NotifyDevice();
        NotifyVolume();
    });

    // Nothing looks at where a paused song is, so one that goes on by itself has to be looked at.
    private void OnPlayerChanged(object? sender, EventArgs e) => dispatcher.Enqueue(() =>
    {
        if (!disposed && IsOnSpotify) Refresh();
    });

    public async Task PlaySpotifyOnAsync(SpotifyDevice device)
    {
        if (!await StreamingShell.Client.PlaySpotifyOnAsync(device.Id) && !disposed)
            ShowStatusNotice(Strings.Format("Devices_Failed.Text", device.Name));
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
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

}
