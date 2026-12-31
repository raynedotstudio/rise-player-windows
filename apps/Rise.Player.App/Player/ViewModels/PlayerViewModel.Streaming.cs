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
        queue.StopLoading();
        var previous = collectionResolutionCts;
        collectionResolutionCts = null;
        previous?.Cancel();
        previous?.Dispose();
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

    // Playback starts as soon as one track is found. The others join the queue as they are, so the next track is usable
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
        collectionResolutionCts = new CancellationTokenSource();
        var token = collectionResolutionCts.Token;
        var number = queue.BeginLoading();
        var expanding = false;
        IsBusy = true;
        try
        {
            var tracks = await getTracks(token);
            if (disposed || token.IsCancellationRequested || tracks.Count == 0) return;
            var first = await StreamingShell.Client.FirstPlayableAsync(tracks, startIndex, token);
            if (disposed || token.IsCancellationRequested) return;
            if (first is null)
            {
                Error = tracks is [{ IsVideo: true }] ? MusicVideoUnavailableMessage() : "No playable tracks were found.";
                return;
            }

            folderScanVersion++;
            queue.BeginGathering(first.Path, first.Place, tracks.Count);
            ApplyQueueReplacement();
            await OpenCurrentAsync();
            if (disposed || token.IsCancellationRequested || tracks.Count == 1) return;
            expanding = true;
            _ = ExpandCollectionQueueAsync(tracks, number, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report(ex); }
        finally
        {
            if (!disposed && !expanding)
            {
                var end = queue.EndLoading(number);
                if (end.EndsBusy) IsBusy = false;
                if (end.IsNewest) ExtendQueueIfRunningOut();
            }
        }
    }

    // Finds the other tracks a few at a time, in the order the queue wants them, so Next lights up first.
    private async Task ExpandCollectionQueueAsync(IReadOnlyList<MusicTrack> tracks, long number, CancellationToken token)
    {
        try
        {
            while (queue.NextToGather() is { Length: > 0 } places)
            {
                if (!PlayerSettingsStore.Instance.StreamingEnabled) return;
                var paths = await StreamingShell.Client.PlayablesAsync(places.Select(place => tracks[place]), token);
                if (disposed || token.IsCancellationRequested) return;

                foreach (var (place, path) in places.Zip(paths))
                {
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
            if (!disposed) queue.EndLoading(number);
        }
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

    // Something else may have been opened while this waited.
    private bool IsNewest(long openVersion) => queue.OpenNumber == openVersion;

    private async Task OpenCurrentAsync()
    {
        IsBusy = true;
        Error = "";
        ShowProperties = false;
        var path = queue.Current;
        var start = queue.Open(PlayerSettingsStore.Instance.StreamingEnabled, streaming.IsYouTubeResolverAvailable, streaming.Find(path) is not null);
        var openVersion = start.Number;
        string? copy = null;
        var copyReason = "";
        if (start.Refusal is { } obstacle)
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
            var switching = UsePlaybackAsync(start.Engine);
            ShowOpening(path);
            await switching;
            Task<byte[]?>? artworkTask = null;
            if (start.LookUp == OpenLookUp.Cover)
            {
                // It can come long before the player has started.
                artworkTask = GetArtworkSafeAsync(path);
                _ = ApplyDeferredArtworkAsync(path, openVersion, artworkTask);
            }
            else if (start.LookUp == OpenLookUp.Details) StartStreamMetadataResolution(path, openVersion);
            var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var props = await playback.OpenAsync(path);
            PerfLog.Measure($"open {(MediaSource.IsYouTubeMusic(path) ? "youtube music" : MediaSource.IsStream(path) ? "stream" : "local")}", openStarted);
            if (disposed || queue.Opened(openVersion, RepeatMode) is not { } missed) return;
            // Recently played has a station under its own name, whatever song is on.
            var playedAs = streaming.Find(path);
            // A station was queued under its own name; what is shown is the song it starts with.
            if (playback is IContinuousPlayback { NowPlaying: { } song } && song.Path == path)
            {
                var info = StreamingShell.Client.NoteStationSong(path, new RemoteTrackInfo(song.Title, song.Artist, song.Album, song.ArtworkUrl));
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
            if (playback is IAdvancedPlaybackService advanced)
            {
                if (missed.Speed) advanced.Control("change the speed", player => player.SetSpeed(PlaybackSpeed));
                if (missed.Repeats is { } repeats) advanced.Control("repeat", player => player.SetRepeats(repeats));
            }
            BroadcastCurrentMediaToExtensions();
            ExtendQueueIfRunningOut();
        }
        catch (Exception ex)
        {
            if (disposed) return;
            var isUnavailable = ex is StreamingPlaybackUnavailableException;
            var after = queue.Failed(openVersion, isUnavailable);
            if (after == AfterFailure.FindCopy)
            {
                copyReason = ex.Message;
                copy = await ResolveFallbackSafeAsync(path);
                // There is none, so this is how it ends, unless something else was opened meanwhile.
                if (copy is null && !disposed) after = queue.Failed(openVersion, isUnavailable: false);
            }
            if (after == AfterFailure.Close)
            {
                HasMedia = false;
                Properties = null;
                Report(ex);
            }
            else Debug.WriteLine(ex);
        }
        if (disposed || !IsNewest(openVersion)) return;

        IsBusy = false;
        VideoPoster = null;
        SyncCurrentQueueItem();
        NotifyNavigation();
        UpdateNextPath();
        Refresh();
        if (copy is not null)
        {
            await PlayCopyAsync(openVersion, path, copy, copyReason);
        }
        else if (HasMedia && !IsPlaying)
        {
            await GuardAsync(playback.TogglePauseAsync);
            Refresh();
        }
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
        if (StreamingShell.Client.OpeningDetails(path) is not { } details) return;
        var opening = new MediaProperties(path, details.Title, details.Artist, details.Album, 0, "")
        {
            IsStream = details.IsStream,
            IsVideo = details.IsVideo,
            AlbumArt = details.ArtworkUrl is null ? StreamingShell.Client.CoverOf(details) : streaming.GetCachedArtwork(path),
        };
        Properties = opening;
        HasMedia = true;
        Position = 0;
        lastFormattedPosSec = -1;
        CurrentTimeText = LeftTimeText = PlaybackTiming.FormatTime(0);
        Duration = Math.Max(1, details.Duration.TotalMilliseconds);
        TotalTimeText = PlaybackTiming.FormatTime((long)details.Duration.TotalMilliseconds);
        RemainingTimeText = "-" + TotalTimeText;
        if (opening.IsVideo) _ = ShowPosterAsync(path, queue.OpenNumber);
    }

    private async Task ShowPosterAsync(string path, long openVersion)
    {
        var poster = MediaSource.IsOnline(path)
            ? Uri.TryCreate(streaming.Find(path)?.ArtworkUrl, UriKind.Absolute, out var url) ? url : null
            : await VideoThumbnailArtwork.LoadAsync(path, PlayerSettingsStore.Instance.CacheVideoThumbnails);
        if (poster is null) return;
        dispatcher.Enqueue(() =>
        {
            if (!disposed && IsBusy && IsNewest(openVersion)) VideoPoster = poster;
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
    private async Task PlayCopyAsync(long openVersion, string path, string copy, string reason)
    {
        if (!queue.PlayCopy(openVersion, path, copy)) return;
        AppLog.Append("streaming.log", $"Playing a song from another source: {reason}");
        if (streaming.Find(path) is { } info) streaming.Register(copy, info);
        ApplyQueueReplacement();
        ShowStatusNotice($"{reason} Playing this song from another source.");
        await OpenCurrentAsync();
    }

    private async Task ApplyDeferredArtworkAsync(string path, long openVersion, Task<byte[]?> artworkTask)
    {
        var art = await artworkTask;
        if (disposed || !IsNewest(openVersion) || art is not { Length: > 0 }) return;
        dispatcher.Enqueue(() => ApplyResolvedStreamArtwork(path, art, openVersion));
    }

    // Stream metadata and artwork load after playback has started, so an online link never waits on metadata.
    private void StartStreamMetadataResolution(string path, long openVersion) => _ = LoadStreamMetadataAsync(path, openVersion);

    private async Task LoadStreamMetadataAsync(string path, long openVersion)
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

    private void ApplyResolvedStreamMetadata(string path, RemoteTrackInfo info, long openVersion)
    {
        if (disposed || !IsNewest(openVersion) || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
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

    private void ApplyResolvedStreamArtwork(string path, byte[] artwork, long openVersion)
    {
        if (disposed || !IsNewest(openVersion) || !string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
            item.UpdateMetadata(item.Title, item.Artist, item.Album, artwork);
        if (Properties is { } shown && shown.Path == path) Properties = shown with { AlbumArt = artwork };
        if (VideoPoster is null && IsBusy && Properties is { IsVideo: true }) _ = ShowPosterAsync(path, openVersion);
    }

    private void OnSongSentHere(object? sender, SentSong sent) => dispatcher.Enqueue(() => OpenSent(new(sent.Song.Path, sent.IsElsewhere)));

    // Another of Spotify's apps has put a song on.
    private void OpenSent(SentPath song)
    {
        if (disposed) return;
        var after = queue.Sent(song, IsBusy, HasMedia, IsShuffling);
        if (after.Do == SentAction.OpenCurrent)
        {
            LastNavigationDirection = after.Forward ? 1 : -1;
            _ = OpenCurrentAsync();
        }
        else if (after.Do == SentAction.OpenAlone) _ = OpenWithSpotifyQueueAsync(song.Path, after.Turn);
    }

    private async Task OpenWithSpotifyQueueAsync(string path, long turn)
    {
        var isNewest = false;
        try
        {
            await OpenAsync([path], scanFolder: false);
            if (!disposed && IsOpen(path)) await TakeSpotifyQueueAsync();
        }
        finally
        {
            if (!disposed) isNewest = queue.EndFollowing(turn);
        }
        if (!isNewest || queue.Count == 0) return;
        UpdateNextPath();
        ExtendQueueIfRunningOut();
    }

    private bool IsOpen(string path) => queue.Count > 0 && string.Equals(queue.Current, path, StringComparison.OrdinalIgnoreCase);

    // What comes after the open song becomes what Spotify has after it.
    private async Task TakeSpotifyQueueAsync()
    {
        var path = queue.Current;
        if (await StreamingShell.Client.SpotifyQueueAsync(path) is not { } theirs || disposed || !IsOpen(path)) return;
        if (!queue.TakeFromSpotify(theirs, IsShuffling)) return;
        IsShuffling = false;
        ShowQueueEdit();
    }

    // As many as Spotify's own queue has. More of them are only looked up once they are that near.
    private const int NamedAhead = 50;
    private const int NamedAtOnce = 4;
    private readonly HashSet<string> beingNamed = new(StringComparer.Ordinal);

    // Spotify only gives the ids of songs that come from its other apps. Call on the UI thread.
    private void NameQueue()
    {
        var current = Math.Max(0, QueueItems.ToList().FindIndex(item => item.IsCurrent));
        var nameless = QueueItems.Skip(current).Take(NamedAhead).Select(item => item.Path).Where(MediaSource.IsSpotify).Distinct()
            .Where(path => streaming.Find(path) is not { Title.Length: > 0, ArtworkUrl.Length: > 0 }).Where(beingNamed.Add).ToArray();
        if (nameless.Length > 0) Run(() => NameQueueAsync(nameless));
    }

    private async Task NameQueueAsync(string[] paths)
    {
        try
        {
            foreach (var some in paths.Chunk(NamedAtOnce))
                await Task.WhenAll(some.Select(NameQueuedAsync));
        }
        finally { beingNamed.ExceptWith(paths); }
    }

    private async Task NameQueuedAsync(string path)
    {
        // The queue can be another one by now.
        if (disposed || !QueueItems.Any(item => item.Path == path)) return;
        RemoteTrackInfo? info;
        try { info = await StreamingShell.Client.SpotifyDetailsAsync(path); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Append("streaming.log", $"Could not name a queued song: {ex.Message}");
            return;
        }
        if (disposed || info is null) return;
        foreach (var item in QueueItems.Where(item => item.Path == path))
        {
            item.UpdateMetadata(info.Title is { Length: > 0 } title ? title : item.Title, info.Artist, info.Album, null);
            item.CoverAddress = AddressOf(info.ArtworkUrl);
        }
    }

    // Spotify's own apps show the same queue, and another device goes on with it.
    private void GiveSpotifyQueue(string? next)
    {
        if (!IsOnSpotify || queue.IsFollowing) return;
        StreamingShell.Client.SetSpotifyQueue(queue.ForSpotify(next, IsShuffling));
    }

    private void OnSpotifyQueueChanged(object? sender, EventArgs e) => dispatcher.Enqueue(() =>
    {
        if (!disposed && !IsBusy && IsOnSpotify && !queue.IsFollowing) Run(TakeSpotifyQueueAsync);
    });

    partial void OnIsBusyChanged(bool value)
    {
        if (!value && !disposed && queue.SentWhileBusy() is { } song) dispatcher.Enqueue(() => OpenSent(song));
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

    // The other device has a volume of its own, which is not kept as the app's.
    private void SetOtherVolume(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (otherDevice is not { Volume: { } before } device || before == value) return;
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
        NotifyVisualiser();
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
        if (!disposed) Refresh();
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
        var openVersion = queue.OpenNumber;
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
