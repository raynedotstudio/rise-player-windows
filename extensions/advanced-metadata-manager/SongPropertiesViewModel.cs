using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Rise.Amm;

public sealed record FormattedLyricLine(string TooltipText, string Text);

public sealed partial class SongPropertiesViewModel : ObservableObject, IPropertiesEditor
{
    private static readonly Regex LrcTimestampRegex = new(
        @"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.Compiled);

    private static readonly Regex EnhancedLrcWordTagRegex = new(
        @"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>",
        RegexOptions.Compiled);

    private readonly AmmHostServices host;
    private readonly Func<MediaTagUpdate, Task<(bool Success, string? Error)>> saveAsync;
    private readonly bool lyricsAvailable;
    private readonly MediaTagData original;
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
        original = data;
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

    private IReadOnlyList<FormattedLyricLine> parsedLrcLines = Array.Empty<FormattedLyricLine>();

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
        parsedLrcLines = ParseLrcLines(Lyrics);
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

        var unison = await host.FetchUnisonLyricsAsync(Title, Artist, Album, null);
        if (unison != null && unison.Lines.Count > 0)
        {
            EditorLyrics = BuildLrcText(unison.Lines);
            OnlineLyricsSource = ResourceStrings.Format("Properties_Lyrics_Source_Unison", unison.Submitter);
            return;
        }

        var lrclib = await host.FetchLrclibLyricsAsync(Title, Artist, Album, 0);
        if (lrclib != null)
        {
            EditorLyrics = lrclib.SyncedText;
            OnlineLyricsSource = ResourceStrings.Get("Properties_Lyrics_Source_Lrclib");
            return;
        }

        OnlineLyricsSource = ResourceStrings.Get("Properties_No_Online_Lyrics");
    }

    private static string BuildLrcText(IReadOnlyList<AmmLyricLine> lines)
    {
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (!line.HasTimestamp) continue;
            var t = TimeSpan.FromMilliseconds(line.TimeMs);
            sb.Append(CultureInfo.InvariantCulture, $"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}]{line.Text}\n");
        }
        return sb.ToString().TrimEnd();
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
        return new PropertyValues(Get, text => field.SetValue(this, text), SavedText(property), isList: true);
    }

    private string SavedText(string property) => property switch
    {
        nameof(Artist) => original.Artist,
        nameof(Genres) => original.Genres,
        nameof(AlbumArtist) => original.AlbumArtist,
        nameof(Composers) => original.Composers,
        nameof(Directors) => original.Video?.Directors,
        nameof(Producers) => original.Video?.Producers,
        nameof(Writers) => original.Video?.Writers,
        nameof(Keywords) => original.Video?.Keywords,
        _ => null,
    } ?? "";

    // Only what was changed, so another window that is open for the same song does not lose what it saved.
    private MediaTagUpdate Changes()
    {
        var before = original;
        return new MediaTagUpdate(
            PathLocation, IsVideo,
            Changed(before.Title, Title), Changed(before.Artist, Artist), Changed(before.Album, Album), Changed(before.Track, Track),
            Changed(before.Genres, Genres), Changed(before.Year, Year), Changed(before.AlbumArtist, AlbumArtist), Changed(before.Disc, Disc),
            Rating == before.Rating ? null : Rating, artworkChanged ? Artwork : null, artworkChanged, lyricsChanged ? Lyrics : null, lyricsChanged,
            Changed(before.Subtitle, Subtitle), Changed(before.Composers, Composers), Changed(before.Conductor, Conductor),
            Changed(before.Grouping, Grouping), Changed(before.BeatsPerMinute, BeatsPerMinute), Changed(before.TrackCount, TrackCount),
            Changed(before.DiscCount, DiscCount), Changed(before.Copyright, Copyright), Changed(before.Comment, Comment),
            CreatedDate, ModifiedDate, datesChanged,
            IsVideo ? VideoChanges(before.Video ?? new VideoTags()) : null,
            Subtitles.Edit);
    }

    private VideoEdit VideoChanges(VideoTags before) => new(
        Changed(before.Description, Description), Changed(before.Directors, Directors), Changed(before.Producers, Producers),
        Changed(before.Writers, Writers), Changed(before.Publisher, Publisher), Changed(before.EncodedBy, EncodedBy),
        Changed(before.AgeRating, AgeRating), Changed(before.Keywords, Keywords), Changed(before.Show, Show),
        Changed(before.Season, Season), Changed(before.Episode, Episode), Changed(before.Network, Network));

    private static string? Changed(string? before, string? now) => (before ?? "") == (now ?? "") ? null : now ?? "";

    private static IReadOnlyList<FormattedLyricLine> ParseLrcLines(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<FormattedLyricLine>();

        var result = new List<(TimeSpan Time, string Text)>();
        foreach (var line in raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var matches = LrcTimestampRegex.Matches(line);
            if (matches.Count == 0) continue;

            var text = EnhancedLrcWordTagRegex.Replace(LrcTimestampRegex.Replace(line, ""), "").Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            foreach (Match match in matches)
            {
                if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
                    continue;
                if (!int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                    continue;

                var ms = 0;
                if (match.Groups[3].Success)
                {
                    var frac = match.Groups[3].Value.PadRight(3, '0')[..3];
                    int.TryParse(frac, NumberStyles.Integer, CultureInfo.InvariantCulture, out ms);
                }

                var time = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(ms);
                result.Add((time, text));
            }
        }

        if (result.Count == 0) return Array.Empty<FormattedLyricLine>();
        result.Sort((a, b) => a.Time.CompareTo(b.Time));

        var formatted = new List<FormattedLyricLine>(result.Count);
        foreach (var (time, text) in result)
            formatted.Add(new FormattedLyricLine(FormatTooltipTime(time), text));
        return formatted;
    }

    private static string FormatTooltipTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
}
