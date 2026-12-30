using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Amm;

public sealed record FormattedLyricLine(string TooltipText, string Text);

public sealed partial class SongPropertiesViewModel : ObservableObject, IPropertiesEditor
{
    private readonly AmmHostServices host;
    private readonly Func<MediaTagUpdate, Task<(bool Success, string? Error)>> saveAsync;
    private readonly bool lyricsAvailable;
    // As the file was, to save only what was changed.
    private readonly TagEdit original;
    private readonly Action<string> convert;
    private bool artworkChanged;
    private bool lyricsChanged;
    private bool datesChanged;

    public event EventHandler? SaveSucceeded;
    public event EventHandler<string>? SaveFailed;

    public SongPropertiesViewModel(
        MediaTagData data,
        AmmHostServices host,
        Func<MediaTagUpdate, Task<(bool Success, string? Error)>> saveAsync,
        bool lyricsAvailable,
        Action<string> convert)
    {
        this.convert = convert;
        Subtitles = new SubtitlesViewModel(data.Path, host);
        this.host = host;
        this.saveAsync = saveAsync;
        this.lyricsAvailable = lyricsAvailable;

        PathLocation = data.Path;
        IsLocal = data.IsLocal;
        IsVideo = data.IsVideo;
        SupportsEmbeddedLyrics = data.SupportsEmbeddedLyrics;

        Title = data.Title;
        Artist = data.Artist;
        Album = data.Album;
        Track = data.Track;
        Genres = data.Genres;
        Year = data.Year;
        AlbumArtist = data.AlbumArtist;
        Disc = data.Disc;
        Bitrate = data.Bitrate;
        Rating = data.Rating;
        Artwork = data.Artwork;
        Lyrics = data.Lyrics;
        EditorLyrics = data.Lyrics;
        Subtitle = data.Subtitle;
        Composers = data.Composers;
        Conductor = data.Conductor;
        Grouping = data.Grouping;
        BeatsPerMinute = data.BeatsPerMinute;
        TrackCount = data.TrackCount;
        DiscCount = data.DiscCount;
        Copyright = data.Copyright;
        Comment = data.Comment;
        Filename = data.Filename;
        Extension = data.Extension;
        OpensWith = data.OpensWith;
        Location = data.Location;
        Size = data.Size;

        CreatedDate = data.CreatedDate;
        ModifiedDate = data.ModifiedDate;
        PendingCreatedDate = data.CreatedDate;
        PendingCreatedTime = data.CreatedDate.TimeOfDay;
        PendingModifiedDate = data.ModifiedDate;
        PendingModifiedTime = data.ModifiedDate.TimeOfDay;

        Resolution = data.Resolution;
        DurationText = data.DurationText;
        SizeInBytes = data.SizeInBytes;

        var video = data.Video ?? new VideoTags();
        Description = video.Description;
        Directors = video.Directors;
        Producers = video.Producers;
        Writers = video.Writers;
        Publisher = video.Publisher;
        EncodedBy = video.EncodedBy;
        AgeRating = video.AgeRating;
        Keywords = video.Keywords;
        Show = video.Show;
        Season = video.Season;
        Episode = video.Episode;
        Network = video.Network;
        original = Typed;

        RefreshLyricsState();
    }

    public string PathLocation { get; }
    public bool IsLocal { get; }
    public bool IsVideo { get; }
    public bool IsAudio => !IsVideo;
    public bool IsReadOnly => !IsLocal;
    public bool SupportsEmbeddedLyrics { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsSaving { get; set; }

    public bool CanSave => IsLocal && !IsSaving;

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    public partial string Artist { get; set; }

    [ObservableProperty] public partial string Album { get; set; }
    [ObservableProperty] public partial string Track { get; set; }
    [ObservableProperty] public partial string Genres { get; set; }
    [ObservableProperty] public partial string Year { get; set; }
    [ObservableProperty] public partial string AlbumArtist { get; set; }
    [ObservableProperty] public partial string Disc { get; set; }
    [ObservableProperty] public partial int Bitrate { get; set; }
    [ObservableProperty] public partial double Rating { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArtwork))]
    public partial byte[]? Artwork { get; set; }

    public bool HasArtwork => Artwork is { Length: > 0 };
    public bool CanEditArtwork => IsLocal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLyrics))]
    [NotifyPropertyChangedFor(nameof(HasNoLyrics))]
    [NotifyPropertyChangedFor(nameof(IsLrcLyrics))]
    [NotifyPropertyChangedFor(nameof(IsStaticLyrics))]
    [NotifyPropertyChangedFor(nameof(FormattedLrcLines))]
    public partial string Lyrics { get; set; }

    [ObservableProperty] public partial string EditorLyrics { get; set; }

    [ObservableProperty] public partial string Subtitle { get; set; }
    [ObservableProperty] public partial string Composers { get; set; }
    [ObservableProperty] public partial string Conductor { get; set; }
    [ObservableProperty] public partial string Grouping { get; set; }
    [ObservableProperty] public partial string BeatsPerMinute { get; set; }
    [ObservableProperty] public partial string TrackCount { get; set; }
    [ObservableProperty] public partial string DiscCount { get; set; }
    [ObservableProperty] public partial string Copyright { get; set; }
    [ObservableProperty] public partial string Comment { get; set; }

    [ObservableProperty] public partial string Filename { get; set; }
    [ObservableProperty] public partial string Extension { get; set; }
    [ObservableProperty] public partial string OpensWith { get; set; }
    [ObservableProperty] public partial string Location { get; set; }
    [ObservableProperty] public partial string Size { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Created))]
    public partial DateTimeOffset CreatedDate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Modified))]
    public partial DateTimeOffset ModifiedDate { get; set; }

    [ObservableProperty] public partial DateTimeOffset PendingCreatedDate { get; set; }
    [ObservableProperty] public partial TimeSpan PendingCreatedTime { get; set; }
    [ObservableProperty] public partial DateTimeOffset PendingModifiedDate { get; set; }
    [ObservableProperty] public partial TimeSpan PendingModifiedTime { get; set; }

    public string Created => IsLocal ? CreatedDate.LocalDateTime.ToString("g", CultureInfo.CurrentCulture) : "—";
    public string Modified => IsLocal ? ModifiedDate.LocalDateTime.ToString("g", CultureInfo.CurrentCulture) : "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    public partial string Resolution { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    public partial string DurationText { get; set; }

    [ObservableProperty] public partial string OnlineLyricsSource { get; set; } = "";

    [ObservableProperty] public partial string Description { get; set; }
    [ObservableProperty] public partial string Directors { get; set; }
    [ObservableProperty] public partial string Producers { get; set; }
    [ObservableProperty] public partial string Writers { get; set; }
    [ObservableProperty] public partial string Publisher { get; set; }
    [ObservableProperty] public partial string EncodedBy { get; set; }
    [ObservableProperty] public partial string AgeRating { get; set; }
    [ObservableProperty] public partial string Keywords { get; set; }
    [ObservableProperty] public partial string Show { get; set; }
    [ObservableProperty] public partial string Season { get; set; }
    [ObservableProperty] public partial string Episode { get; set; }
    [ObservableProperty] public partial string Network { get; set; }

    public long SizeInBytes { get; }

    /// <summary>A frame of the video, shown while it has no picture of its own.</summary>
    [ObservableProperty] public partial byte[]? Still { get; set; }

    /// <summary>Whether the player is still looking into the file.</summary>
    [ObservableProperty] public partial bool IsInspecting { get; set; }

    /// <summary>What is inside the file. Null until it is known, and when it cannot be.</summary>
    public MediaInspection? Inspection { get; private set; }

    /// <summary>The subtitles inside a video.</summary>
    public SubtitlesViewModel Subtitles { get; }

    [RelayCommand]
    private void Convert() => convert(PathLocation);

    /// <summary>Looks into a video. It opens the file again, so the window does not wait for it.</summary>
    public async Task InspectAsync()
    {
        if (!IsLocal) return;
        IsInspecting = true;
        var still = HasArtwork ? null : host.GetVideoStillAsync(PathLocation);
        var subtitles = Subtitles.LoadAsync();
        Inspection = await host.InspectAsync(PathLocation);
        await subtitles;
        if (Inspection?.Video is [var picture, ..] && picture.Width > 0) Resolution = $"{picture.Width} × {picture.Height}";
        if (Inspection is { DurationMs: > 0 } media) DurationText = MediaText.Time(media.DurationMs);
        IsInspecting = false;
        if (still is not null) Still = await still;
    }

    private IReadOnlyList<FormattedLyricLine> parsedLrcLines = [];

    public string HeaderSubtitle => IsVideo
        ? (Resolution == "—" ? DurationText : $"{Resolution} • {DurationText}")
        : Artist;

    public bool HasLyrics => !string.IsNullOrWhiteSpace(Lyrics);
    public bool HasNoLyrics => !HasLyrics;
    public bool IsLrcLyrics => HasLyrics && parsedLrcLines.Count > 0;
    public bool IsStaticLyrics => HasLyrics && parsedLrcLines.Count == 0;
    public IReadOnlyList<FormattedLyricLine> FormattedLrcLines => parsedLrcLines;

    partial void OnLyricsChanged(string value)
    {
        EditorLyrics = value;
        RefreshLyricsState();
    }

    private void RefreshLyricsState()
    {
        parsedLrcLines = HasLyrics
            ? [.. host.Tags.Core.SungLines(Lyrics).Select(line => new FormattedLyricLine(FormatTooltipTime(TimeSpan.FromMilliseconds(line.TimeMs)), line.Text))]
            : [];
        OnPropertyChanged(nameof(HasLyrics));
        OnPropertyChanged(nameof(HasNoLyrics));
        OnPropertyChanged(nameof(IsLrcLyrics));
        OnPropertyChanged(nameof(IsStaticLyrics));
        OnPropertyChanged(nameof(FormattedLrcLines));
    }

    // These commands call the player, which can fail (a file that cannot be read or written, no app to open it).
    // Without FlowExceptionsToTaskScheduler the command rethrows on the UI thread and closes the player.
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task PickArtworkAsync()
    {
        if (!IsLocal) return;
        var bytes = await host.PickArtworkAsync();
        if (bytes == null || bytes.Length == 0) return;
        Artwork = bytes;
        artworkChanged = true;
    }

    [RelayCommand]
    private void RemoveArtwork()
    {
        if (!IsLocal) return;
        Artwork = null;
        artworkChanged = true;
        if (IsVideo && Still is null) _ = ShowStillAsync();
    }

    private async Task ShowStillAsync() => Still = await host.GetVideoStillAsync(PathLocation);

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ExportArtworkAsync()
    {
        if (Artwork == null || Artwork.Length == 0) return;
        var suggested = IsVideo || string.IsNullOrWhiteSpace(Album) ? Title : Album;
        await host.ExportArtworkAsync(Artwork, string.IsNullOrWhiteSpace(suggested) ? ResourceStrings.Get("Properties_Default_Cover_Name") : suggested);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ImportLrcLyricsAsync()
    {
        if (!SupportsEmbeddedLyrics) return;
        var content = await host.PickLrcLyricsAsync();
        if (content == null) return;
        Lyrics = content;
        lyricsChanged = true;
    }

    [RelayCommand]
    private void ApplyEditorLyrics()
    {
        if (!SupportsEmbeddedLyrics) return;
        Lyrics = EditorLyrics ?? "";
        lyricsChanged = true;
    }

    // Fills the editor only. Nothing is written to the file until the user saves.
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task FetchOnlineLyricsAsync()
    {
        if (!SupportsEmbeddedLyrics || !lyricsAvailable) return;

        if (await host.FindLyricsAsync(Title, Artist, Album) is { } found)
        {
            EditorLyrics = found.SyncedText;
            OnlineLyricsSource = found.Credit.Source == "Unison"
                ? ResourceStrings.Format("Properties_Lyrics_Source_Unison", found.Credit.Submitter)
                : ResourceStrings.Get("Properties_Lyrics_Source_Lrclib");
            return;
        }

        OnlineLyricsSource = ResourceStrings.Get("Properties_No_Online_Lyrics");
    }

    [RelayCommand]
    private void ApplyCreatedDate()
    {
        if (!IsLocal) return;
        var d = PendingCreatedDate.Date;
        CreatedDate = new DateTimeOffset(d.Year, d.Month, d.Day, PendingCreatedTime.Hours, PendingCreatedTime.Minutes, PendingCreatedTime.Seconds, CreatedDate.Offset);
        datesChanged = true;
    }

    [RelayCommand]
    private void ApplyModifiedDate()
    {
        if (!IsLocal) return;
        var d = PendingModifiedDate.Date;
        ModifiedDate = new DateTimeOffset(d.Year, d.Month, d.Day, PendingModifiedTime.Hours, PendingModifiedTime.Minutes, PendingModifiedTime.Seconds, ModifiedDate.Offset);
        datesChanged = true;
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task OpenFileLocationAsync()
    {
        if (IsLocal) await host.OpenFileLocationAsync(PathLocation);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task OpenWindowsPropertiesAsync()
    {
        if (IsLocal) await host.OpenWindowsPropertiesAsync(PathLocation);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ChangeOpensWithAsync()
    {
        if (!IsLocal) return;
        await host.OpenWithDialogAsync(PathLocation);
        OpensWith = await host.GetDefaultAppNameAsync(PathLocation);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!IsLocal || IsSaving) return;
        IsSaving = true;
        try
        {
            var (success, error) = await saveAsync(Changes());
            if (success)
            {
                SaveSucceeded?.Invoke(this, EventArgs.Empty);
                return;
            }
            SaveFailed?.Invoke(this, string.IsNullOrWhiteSpace(error)
                ? ResourceStrings.Get("Errors_Could_Not_Write_Metadata")
                : error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>The separate values of a field that can have several.</summary>
    public PropertyValues ValuesOf(string property)
    {
        var field = GetType().GetProperty(property)!;
        string Get() => (string?)field.GetValue(this) ?? "";
        var saved = (string?)typeof(TagEdit).GetProperty(property)!.GetValue(original) ?? "";
        return new PropertyValues(host.Tags.Core, Get, text => field.SetValue(this, text), saved, isList: true);
    }

    // The lyrics and the picture are not here, as the window may show ones the file does not have.
    private TagEdit Typed => new()
    {
        Title = Title,
        Subtitle = Subtitle,
        Artist = Artist,
        Album = Album,
        AlbumArtist = AlbumArtist,
        Composers = Composers,
        Conductor = Conductor,
        Genres = Genres,
        Grouping = Grouping,
        Copyright = Copyright,
        Comment = Comment,
        Description = Description,
        Directors = Directors,
        Producers = Producers,
        Writers = Writers,
        Publisher = Publisher,
        EncodedBy = EncodedBy,
        AgeRating = AgeRating,
        Keywords = Keywords,
        Show = Show,
        Network = Network,
        Season = Season,
        Episode = Episode,
        Year = Year,
        Track = Track,
        TrackCount = TrackCount,
        Disc = Disc,
        DiscCount = DiscCount,
        BeatsPerMinute = BeatsPerMinute,
        Rating = Rating,
    };

    private MediaTagUpdate Changes() => new(
        PathLocation, IsVideo,
        host.Tags.Core.Changes(Typed, original) with
        {
            Lyrics = lyricsChanged ? Lyrics : null,
            Artwork = artworkChanged ? Artwork ?? [] : null,
        },
        datesChanged ? CreatedDate.ToUnixTimeMilliseconds() : null,
        datesChanged ? ModifiedDate.ToUnixTimeMilliseconds() : null,
        Subtitles.Edit);

    private static string FormatTooltipTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
}
