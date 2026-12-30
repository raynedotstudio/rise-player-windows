using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>A song in the list of an album's properties.</summary>
public sealed partial class AlbumSongRow(AlbumSong song) : ObservableObject
{
    public AlbumSong Song { get; private set; } = song;
    public string Duration { get; } = MediaText.Time(song.DurationMs);

    /// <summary>Changes when the song is dragged to another disc.</summary>
    public uint Disc { get; set; } = song.Disc;

    [ObservableProperty] public partial string Track { get; set; } = NumberText(song.Track);
    [ObservableProperty] public partial string Title { get; set; } = song.Title;

    /// <summary>What is typed, beside what the file has.</summary>
    public TypedSong Typed => new(
        Song.Path, Song.IsKnown, Title, Track, NumberText(Disc),
        new AlbumSongEdit(Song.Path, Song.Title, NumberText(Song.Track), NumberText(Song.Disc)));

    /// <summary>Shows what the file has now. What the user typed here stays.</summary>
    public void Refresh(AlbumSong now)
    {
        var last = Song;
        Song = now;
        if (Disc == last.Disc) Disc = now.Disc;
        if (Title == last.Title) Title = now.Title;
        if (Track == NumberText(last.Track)) Track = NumberText(now.Track);
    }

    internal static string NumberText(uint number) => MediaTagService.NumberText(number);
}

/// <summary>The heading of a disc in the list of songs.</summary>
public sealed record AlbumDisc(uint Number);

public sealed partial class AlbumPropertiesViewModel : ObservableObject, IPropertiesEditor
{
    private readonly AmmHostServices host;
    private readonly Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync;
    private readonly Func<string, Task> openSong;
    private readonly HashSet<string> mixed;
    private readonly TagEdit original;
    private readonly Dictionary<string, PropertyValues> values = new(StringComparer.Ordinal);
    private bool artworkChanged;
    private double? changedRating;

    public event EventHandler? SaveSucceeded;
    public event EventHandler<string>? SaveFailed;

    public AlbumPropertiesViewModel(AlbumTags album, AmmHostServices host, Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync, Func<string, Task> openSong)
    {
        this.host = host;
        this.saveAsync = saveAsync;
        this.openSong = openSong;
        mixed = new HashSet<string>(album.Mixed, StringComparer.OrdinalIgnoreCase);

        var tags = album.Details;
        Album = tags.Album ?? "";
        AlbumArtist = tags.AlbumArtist ?? "";
        Artist = tags.Artist ?? "";
        Genres = tags.Genres ?? "";
        Year = AlbumSongRow.NumberText(tags.Year);
        TrackCount = AlbumSongRow.NumberText(tags.TrackCount);
        Disc = AlbumSongRow.NumberText(tags.Disc);
        DiscCount = AlbumSongRow.NumberText(tags.DiscCount);
        Composers = tags.Composers ?? "";
        Conductor = tags.Conductor ?? "";
        Grouping = tags.Grouping ?? "";
        Publisher = tags.Publisher ?? "";
        EncodedBy = tags.EncodedBy ?? "";
        Copyright = tags.Copyright ?? "";
        Comment = tags.Comment ?? "";
        Rating = tags.Rating ?? -1;
        Artwork = tags.Artwork;
        original = Typed;

        Songs = album.Songs.Select(song => new AlbumSongRow(song)).ToArray();
        var discs = Songs.GroupBy(row => row.Disc).ToArray();
        foreach (var disc in discs)
        {
            if (discs.Length > 1) SongItems.Add(new AlbumDisc(disc.Key));
            foreach (var row in disc) SongItems.Add(row);
        }
        foreach (var property in EditedTexts)
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(property);
            var isList = property is nameof(AlbumArtist) or nameof(Artist) or nameof(Genres) or nameof(Composers);
            if (!album.Values.TryGetValue(name, out var different) && !isList) continue;
            var field = GetType().GetProperty(property)!;
            string Get() => (string?)field.GetValue(this) ?? "";
            values[property] = new PropertyValues(host.Tags.Core, Get, text => field.SetValue(this, text), Get(), isList, different, album.Songs.Count(song => song.IsKnown));
        }
        var length = MediaText.Time(album.Songs.Sum(song => song.DurationMs));
        HeaderSubtitle = MediaText.Join(CountText(Songs.Count), length);
        Files = AlbumFiles.Of(album, length);
    }

    private static readonly string[] EditedTexts =
    [
        nameof(Album), nameof(AlbumArtist), nameof(Artist), nameof(Genres), nameof(Year), nameof(TrackCount), nameof(Disc), nameof(DiscCount),
        nameof(Composers), nameof(Conductor), nameof(Grouping), nameof(Publisher), nameof(EncodedBy), nameof(Copyright), nameof(Comment)
    ];

    public IReadOnlyList<AlbumSongRow> Songs { get; private set; }

    /// <summary>The songs in the order they are shown, with an <see cref="AlbumDisc"/> before each disc when there are several.</summary>
    public ObservableCollection<object> SongItems { get; } = [];
    public AlbumFiles Files { get; }
    public string HeaderSubtitle { get; }
    public bool IsReadOnly => false;
    public bool CanEditArtwork => true;
    public double Rating { get; }

    [ObservableProperty] public partial string Album { get; set; }
    [ObservableProperty] public partial string AlbumArtist { get; set; }
    [ObservableProperty] public partial string Artist { get; set; }
    [ObservableProperty] public partial string Genres { get; set; }
    [ObservableProperty] public partial string Year { get; set; }
    [ObservableProperty] public partial string TrackCount { get; set; }
    [ObservableProperty] public partial string Disc { get; set; }
    [ObservableProperty] public partial string DiscCount { get; set; }
    [ObservableProperty] public partial string Composers { get; set; }
    [ObservableProperty] public partial string Conductor { get; set; }
    [ObservableProperty] public partial string Grouping { get; set; }
    [ObservableProperty] public partial string Publisher { get; set; }
    [ObservableProperty] public partial string EncodedBy { get; set; }
    [ObservableProperty] public partial string Copyright { get; set; }
    [ObservableProperty] public partial string Comment { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArtwork))]
    public partial byte[]? Artwork { get; set; }

    public bool HasArtwork => Artwork is { Length: > 0 };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; set; }

    public bool CanSave => !IsSaving;

    /// <summary>Shown beside the stars when the songs do not have the same.</summary>
    public string RatingCaption => mixed.Contains(nameof(Rating)) ? ResourceStrings.Get("Album_Mixed") : "";

    /// <summary>The separate values of a field. Null for one that has only one, which every song has.</summary>
    public PropertyValues? ValuesOf(string property) => values.GetValueOrDefault(property);

    public void ChangeRating(double value) => changedRating = value;

    /// <summary>Numbers the songs after they were dragged into another order, or to another disc.</summary>
    public void ApplyOrder()
    {
        // A song can be dropped above the first heading, and is then the first of that disc.
        var heading = SongItems.IndexOf(SongItems.OfType<AlbumDisc>().FirstOrDefault()!);
        if (heading > 0) SongItems.Move(heading, 0);

        var before = Songs.ToList();
        var places = host.Tags.Core.Number(
            before.Select(row => new NumberedSong(row.Disc, uint.TryParse(row.Track, out var track) ? track : 0, row.Song.IsKnown)),
            SongItems.Select(item => item is AlbumDisc disc ? new SongLine(Disc: disc.Number) : new SongLine(Song: before.IndexOf((AlbumSongRow)item))));
        foreach (var place in places)
        {
            var row = before[place.Song];
            row.Disc = place.Disc;
            if (place.Track is { } number) row.Track = AlbumSongRow.NumberText(number);
        }
        Songs = places.Select(place => before[place.Song]).ToArray();
    }

    /// <summary>Moves a song up or down by one, as dragging it does.</summary>
    public void Move(AlbumSongRow row, int by)
    {
        var from = SongItems.IndexOf(row);
        var to = from + by;
        if (from < 0 || to < 0 || to >= SongItems.Count) return;
        // Above the first heading there is no disc.
        if (to == 0 && SongItems[0] is AlbumDisc) return;
        SongItems.Move(from, to);
        ApplyOrder();
    }

    /// <summary>Opens the properties of a song in their own window.</summary>
    [RelayCommand(FlowExceptionsToTaskScheduler = true, AllowConcurrentExecutions = true)]
    private Task OpenSongAsync(AlbumSongRow row) => openSong(row.Song.Path);

    public async Task RefreshSongAsync(string path)
    {
        if (Songs.FirstOrDefault(row => string.Equals(row.Song.Path, path, StringComparison.OrdinalIgnoreCase)) is not { } row) return;
        if ((await host.Tags.ReadAlbumAsync(new[] { row.Song.Path })).Songs is [var now]) row.Refresh(now);
    }

    internal static string CountText(int count) =>
        count == 1 ? ResourceStrings.Get("Album_OneSong") : ResourceStrings.Format("Album_Songs", count);

    private TagEdit Typed => new()
    {
        Album = Album,
        AlbumArtist = AlbumArtist,
        Artist = Artist,
        Genres = Genres,
        Year = Year,
        TrackCount = TrackCount,
        Disc = Disc,
        DiscCount = DiscCount,
        Composers = Composers,
        Conductor = Conductor,
        Grouping = Grouping,
        Publisher = Publisher,
        EncodedBy = EncodedBy,
        Copyright = Copyright,
        Comment = Comment,
    };

    // Only what was changed, so the songs keep what they do not have alike.
    private AlbumUpdate Changes()
    {
        var core = host.Tags.Core;
        var edit = core.Changes(Typed, original) with { Rating = changedRating, Artwork = artworkChanged ? Artwork ?? [] : null };
        var changes = values
            .Select(pair => (Name: JsonNamingPolicy.CamelCase.ConvertName(pair.Key), pair.Value.Change))
            .Where(value => value.Change is not null)
            .ToDictionary(value => value.Name, value => value.Change!);
        return core.UpdateOf(edit, changes, Songs.Select(row => row.Typed));
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task PickArtworkAsync()
    {
        if (await host.PickArtworkAsync() is not { Length: > 0 } picked) return;
        Artwork = picked;
        artworkChanged = true;
    }

    [RelayCommand]
    private void RemoveArtwork()
    {
        Artwork = null;
        artworkChanged = true;
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task ExportArtworkAsync()
    {
        if (Artwork is { Length: > 0 } artwork)
            await host.ExportArtworkAsync(artwork, string.IsNullOrWhiteSpace(Album) ? ResourceStrings.Get("Properties_Default_Cover_Name") : Album);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private Task OpenFileLocationAsync() => host.OpenFileLocationAsync(Songs[0].Song.Path);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        try
        {
            var update = Changes();
            var (success, error) = update.Paths.Count == 0 ? (true, null) : await saveAsync(update);
            if (success) SaveSucceeded?.Invoke(this, EventArgs.Empty);
            else SaveFailed?.Invoke(this, string.IsNullOrWhiteSpace(error) ? ResourceStrings.Get("Errors_Could_Not_Write_Metadata") : error);
        }
        finally
        {
            IsSaving = false;
        }
    }
}

/// <summary>What the files of an album are like together.</summary>
public sealed record AlbumFiles(string Location, string Count, string Types, string Size, string Length, string Bitrate, string Created, string Modified)
{
    internal static AlbumFiles Of(AlbumTags album, string length)
    {
        var files = album.Files;
        var kbps = album.Songs.Select(song => song.Kbps).Where(rate => rate > 0).ToArray();
        return new AlbumFiles(
            files.Folder ?? ResourceStrings.Get("Album_Several_Folders"),
            AlbumPropertiesViewModel.CountText(album.Songs.Count),
            string.Join(", ", files.Kinds),
            files.Bytes is { } bytes ? MediaTagService.FormatFileSize(bytes) : "",
            length,
            kbps.Length == 0 ? "" : kbps.Min() == kbps.Max() ? $"{kbps[0]} kbps" : $"{kbps.Min()}–{kbps.Max()} kbps",
            DateText(files.CreatedMs), DateText(files.ModifiedMs));
    }

    private static string DateText(long? unixMs) =>
        unixMs is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("g", CultureInfo.CurrentCulture) : "";
}
