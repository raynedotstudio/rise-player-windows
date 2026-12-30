using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

public sealed record MediaProperties(string Path, string Title, string Artist, string Album,
    long Size, string Tracks)
{
    public bool IsVideo { get; init; }
    public bool IsStream { get; init; }
    /// <summary>How a 360° or 180° video is laid out. Null for an ordinary one.</summary>
    public SphereLayout? SphereLayout { get; init; }
    public byte[]? AlbumArt { get; init; }
    public string ArtworkError { get; init; } = "";
    public string SizeText => IsStream ? "Network stream" : $"{Size:N0} bytes";
}

public readonly record struct PlaybackState(bool IsPlaying, bool IsSeekable, long Position, long Duration);

public enum TransportCommand
{
    Play,
    Pause,
    Stop,
    Next,
    Previous
}

public enum AudioVisualisation
{
    AlbumArt,
    Alchemy,
    Bars,
    Scope,
    OceanMist,
    FireStorm,
    Battery,
    Ambience,
    Particle,
    Plenoptic,
    Custom,
    ArtistImages,
    SpotifyCanvas
}
public enum SoundProfile { Off, Flat, BassBoost, Vocal, TrebleBoost, NightMode, Cinema }
public enum PlaybackTrackType { Audio, Subtitle, Video }

public sealed partial class QueueItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public QueueItem(int index, string path, string title, string artist, string album, byte[]? artwork, bool isCurrent)
    {
        Index = index;
        Path = path;
        _title = title;
        _artist = artist;
        _album = album;
        _artwork = artwork;
        _isCurrent = isCurrent;
    }

    /// <summary>The song's place in the queue's list, which is not where it plays while shuffling.</summary>
    public int Index { get; private set; }
    public string Path { get; }

    private TimeSpan _duration;

    /// <summary>How long the song is; zero until that is known.</summary>
    public TimeSpan Duration
    {
        get => _duration;
        set { if (SetProperty(ref _duration, value)) OnPropertyChanged(nameof(DurationText)); }
    }

    public string DurationText => Duration > TimeSpan.Zero ? Rise.App.Player.PlaybackTiming.FormatTime((long)Duration.TotalMilliseconds) : "";

    /// <summary>Whether Smart queue chose the song.</summary>
    public bool IsSuggested { get; init; }

    /// <summary>Whether the search text is in the song's title, artist or album.</summary>
    public bool Mentions(string text) => $"{Title}\n{Artist}\n{Album}".Contains(text, StringComparison.CurrentCultureIgnoreCase);

    // Takes on the state of a newer row for the same song. keepDetails is for a newer row that does not know them yet.
    internal void Take(QueueItem newer, bool keepDetails)
    {
        Index = newer.Index;
        IsCurrent = newer.IsCurrent;
        if (newer.Duration > TimeSpan.Zero) Duration = newer.Duration;
        if (!keepDetails) UpdateMetadata(newer.Title, newer.Artist, newer.Album, newer.Artwork);
        CoverAddress = newer.CoverAddress;
    }

    private string _title;
    private string _artist;
    private string _album;

    public string Title => _title;
    public string Artist => _artist;
    public string Album => _album;
    private byte[]? _artwork;

    // Tags are filled in after the row is visible, so opening a large queue never blocks on disk reads.
    internal void UpdateMetadata(string title, string artist, string album, byte[]? artwork)
    {
        var changedIdentity = false;
        changedIdentity |= SetProperty(ref _title, title, nameof(Title));
        changedIdentity |= SetProperty(ref _artist, artist, nameof(Artist));
        changedIdentity |= SetProperty(ref _album, album, nameof(Album));
        if (changedIdentity)
        {
            OnPropertyChanged(nameof(ArtistAlbum));
            OnPropertyChanged(nameof(HasArtistAlbum));
        }
        if (artwork is not null) Artwork = artwork;
    }

    private Uri? _coverAddress;

    /// <summary>Where a streamed song's cover is. A row fetches it once it is seen, as a queue can be thousands long.</summary>
    public Uri? CoverAddress
    {
        get => _coverAddress;
        set => SetProperty(ref _coverAddress, value);
    }

    public byte[]? Artwork
    {
        get => _artwork;
        set
        {
            if (SetProperty(ref _artwork, value))
            {
                OnPropertyChanged(nameof(HasArtwork));
                OnPropertyChanged(nameof(HasArtworkNotCurrent));
            }
        }
    }

    public string ArtistAlbum => string.IsNullOrWhiteSpace(Album) ? Artist : string.IsNullOrWhiteSpace(Artist) ? Album : $"{Artist} \u00B7 {Album}";
    public bool HasArtwork => Artwork is { Length: > 0 };
    public bool HasArtistAlbum => !string.IsNullOrEmpty(ArtistAlbum);

    private bool _isCurrent;

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (SetProperty(ref _isCurrent, value))
                OnPropertyChanged(nameof(HasArtworkNotCurrent));
        }
    }

    public bool HasArtworkNotCurrent => HasArtwork && !IsCurrent;
}

public sealed record PlaybackTrack(PlaybackTrackType Type, int Id, string Title, string Language, string Codec, bool IsSelected,
    int Width = 0, int Height = 0, long Bitrate = 0, bool IsSecondary = false, bool IsPicture = false)
{
    // What the core calls captions that a machine made from what is said.
    private const string HeardCaptions = "auto-generated";

    public string Label
    {
        get
        {
            if (Type == PlaybackTrackType.Video)
            {
                var res = Height > 0 ? $"{Height}p" : (Width > 0 ? $"{Width}px" : $"Video {Id}");
                var rate = Bitrate > 0 ? $" ({Bitrate / 1000.0:0} kbps)" : "";
                var codec = string.IsNullOrWhiteSpace(Codec) ? "" : $" [{Codec}]";
                return string.IsNullOrWhiteSpace(Title) ? $"{res}{rate}{codec}" : $"{Title} ({res}{rate})";
            }
            if (Type == PlaybackTrackType.Subtitle && !string.IsNullOrWhiteSpace(Language))
            {
                // Language name is shown in the app language; the track title adds a qualifier such as SDH or Traditional.
                var name = LanguageDisplayName(Language);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var qualifier = string.IsNullOrWhiteSpace(Title) || Title.Equals(Language, StringComparison.OrdinalIgnoreCase)
                        ? null
                        : Title == HeardCaptions ? Strings.Get("Menu_Captions_Auto.Text") : Title.Trim();
                    return qualifier == null || qualifier.Equals(name, StringComparison.OrdinalIgnoreCase)
                        ? name
                        : $"{name} ({qualifier})";
                }
            }
            if (Type == PlaybackTrackType.Audio && string.IsNullOrWhiteSpace(Title) && LanguageDisplayName(Language) is { Length: > 0 } spoken)
                return spoken;
            return string.IsNullOrWhiteSpace(Title)
                ? $"{Type} {Id}" + (string.IsNullOrWhiteSpace(Language) ? "" : $" ({Language})")
                : Title + (string.IsNullOrWhiteSpace(Language) ? "" : $" ({Language})");
        }
    }

    private static string? LanguageDisplayName(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        try
        {
            return new System.Globalization.CultureInfo(code.Trim()).DisplayName;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return null;
        }
    }
}

public interface IPlaybackTrackService
{
    IReadOnlyList<PlaybackTrack> GetTracks();
}

public sealed record AudioDeviceInfo(string Name, string Description);

public interface IAdvancedPlaybackService
{
    void ExecuteCommand(string command);
    string ReadProperty(string name);
    void WriteProperty(string name, string value);
    /// <summary>Changes how the item plays. <paramref name="what"/> is for the message when that fails, such as "change the speed".</summary>
    void Control(string what, Action<RisePlayer> change);
    IReadOnlyList<AudioDeviceInfo> GetAudioDevices();
    IReadOnlyList<ChapterItem> GetChapters(double durationMs);
    PlaybackRequirement GetAvailableFeatures();
    /// <summary>What to show of the playback itself. Lines of subtitles are only looked for in a video.</summary>
    RiseReadings GetReadings(bool isVideo);
    /// <summary>The shape of the picture as it is shown. 0 until that is known.</summary>
    double GetVideoAspect();
}

public interface IPlaybackService : IDisposable
{
    event EventHandler<string>? Failed;
    Task<MediaProperties> OpenAsync(string path);
    Task TogglePauseAsync();
    Task StopAsync();
    void Seek(long milliseconds);
    int Volume { get; set; }
    bool CanSetVolume { get; }
    /// <summary>Silences the output without losing <see cref="Volume"/>.</summary>
    bool IsMuted { get; set; }
    PlaybackState GetState();
}

public interface IFilePicker
{
    Task<IReadOnlyList<string>> PickAsync();
    Task<IReadOnlyList<string>> PickFilesAsync(IReadOnlyList<string> extensions);
    Task<IReadOnlyList<string>> PickMultipleFilesAsync(IReadOnlyList<string> extensions);
    Task<string?> PickSaveFileAsync(string suggestedName, IReadOnlyDictionary<string, IReadOnlyList<string>> choices);
}

public interface IClipboardImage
{
    Task SetImageFromFileAsync(string path);
}

public interface IFolderPicker
{
    Task<IReadOnlyList<string>> PickAsync();

    Task<string?> PickFolderPathAsync();
}

/// <summary>The song an endless item (a radio station) has moved on to; <see cref="Path"/> is the item's queue path.</summary>
public sealed record NowPlayingChange(string Path, string Title, string Artist, string Album, string? ArtworkUrl);

/// <summary>
/// An engine whose item can play many songs in turn without the queue moving, as a radio station does. It reports
/// each song, and moves the item on when asked.
/// </summary>
public interface IContinuousPlayback
{
    event EventHandler<NowPlayingChange>? NowPlayingChanged;

    /// <summary>The song the open item is on; null when it is not an endless item.</summary>
    NowPlayingChange? NowPlaying { get; }

    /// <summary>True while the open item can move on to another song by itself.</summary>
    bool CanSkip { get; }

    Task SkipAsync();
}

/// <summary>Finds an album's animated cover (Apple Music motion art), or null when it has none or it is turned off.</summary>
public interface IAnimatedArtworkSource
{
    Task<Uri?> FindAsync(string album, string artist, System.Threading.CancellationToken cancellationToken);
}

/// <summary>An engine that can get ready in the background, so the first item opened does not wait for it.</summary>
public interface IPlaybackWarmUp
{
    void WarmUp();
}

/// <summary>An engine that can get a queue's next item ready while the current one plays.</summary>
public interface INextItemPlayback
{
    void PrepareNext(string path);
}

/// <summary>An engine that can play every song at about the same loudness.</summary>
public interface ISmartVolumePlayback
{
    bool SmartVolume { get; set; }
}

/// <summary>An engine other than mpv that can play faster and slower.</summary>
public interface ISpeedPlayback
{
    void SetSpeed(double speed, bool keepsPitch);
}

/// <summary>An engine that can fade between songs.</summary>
public interface ICrossfadePlayback
{
    /// <summary>How long the fade lasts; 0 turns it off.</summary>
    int CrossfadeSeconds { get; set; }
}

public interface IPlaybackCompletionSource
{
    event EventHandler? Completed;
}

/// <summary>An engine that plays one streaming service's own items (Apple Music songs, Spotify tracks) beside mpv.</summary>
public interface IStreamingPlayback : IPlaybackService
{
    PlaybackEngine Engine { get; }
}

/// <summary>
/// The service's own player cannot play this song here: not at all on this PC (no subscription, no protected-audio
/// support), or not right now (the service is limiting requests, or the song would not start). The song can still be
/// played from another source.
/// </summary>
public sealed class StreamingPlaybackUnavailableException(string message) : InvalidOperationException(message);

public interface IUiDispatcher
{
    void Enqueue(Action action);
}
