using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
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

    /// <summary>What the user changed. Null when nothing.</summary>
    public AlbumSongEdit? Edit
    {
        get
        {
            var title = Title == Song.Title ? null : Title;
            var track = Track == NumberText(Song.Track) ? null : Track;
            var disc = Disc == Song.Disc ? null : NumberText(Disc);
            return title is null && track is null && disc is null ? null : new AlbumSongEdit(Song.Path, title, track, disc);
        }
    }

    /// <summary>Shows what the file has now. What the user typed here stays.</summary>
    public void Refresh(AlbumSong now)
    {
        var (title, track) = Edit is { } edit ? (edit.Title, edit.Track) : (null, null);
        if (Disc == Song.Disc) Disc = now.Disc;
        Song = now;
        Title = title ?? now.Title;
        Track = track ?? NumberText(now.Track);
    }

    internal static string NumberText(uint number) => number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "";
}

/// <summary>The heading of a disc in the list of songs.</summary>
public sealed record AlbumDisc(uint Number);

public sealed partial class AlbumPropertiesViewModel : ObservableObject, IPropertiesEditor
{
    private readonly AmmHostServices host;
    private readonly Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync;
    private readonly Func<string, Task> openSong;
    private readonly HashSet<string> mixed;
    private readonly AlbumEdit original;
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

        Songs = album.Songs
            .OrderBy(song => song.Disc).ThenBy(song => song.Track == 0).ThenBy(song => song.Track)
            .Select(song => new AlbumSongRow(song)).ToArray();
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
            values[property] = new PropertyValues(Get, text => field.SetValue(this, text), Get(), isList, different, album.Songs.Count(song => song.IsKnown));
        }
        var length = MediaText.Time(album.Songs.Sum(song => song.DurationMs));
        HeaderSubtitle = MediaText.Join(CountText(Songs.Count), length);
        Files = AlbumFiles.Of(album.Songs, length);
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

        var before = Songs.GroupBy(row => row.Disc).ToDictionary(disc => disc.Key, disc => disc.ToArray());
        var number = SongItems.FirstOrDefault() is AlbumSongRow first ? first.Disc : 0;
        foreach (var item in SongItems)
        {
            if (item is AlbumDisc disc) number = disc.Number;
            else if (item is AlbumSongRow { Song.IsKnown: true } row) row.Disc = number;
        }
        Songs = SongItems.OfType<AlbumSongRow>().ToArray();
        foreach (var disc in Songs.GroupBy(row => row.Disc))
        {
            var now = disc.ToArray();
            var old = before.GetValueOrDefault(disc.Key) ?? [];
            if (now.SequenceEqual(old)) continue;
            var numbers = NumbersFor(now, old);
            for (var i = 0; i < now.Length; i++)
                if (now[i].Song.IsKnown) now[i].Track = AlbumSongRow.NumberText(numbers[i]);
        }
    }

    // The songs of an album that is not whole keep its numbers between them. Otherwise they count from 1.
    private static uint[] NumbersFor(AlbumSongRow[] now, AlbumSongRow[] old)
    {
        var numbers = now.Select(row => uint.TryParse(row.Track, out var track) ? track : 0).Order().ToArray();
        var canKeep = now.Length == old.Length && !now.Except(old).Any() && numbers[0] > 0 && numbers.Distinct().Count() == numbers.Length;
        return canKeep ? numbers : Enumerable.Range(1, now.Length).Select(i => (uint)i).ToArray();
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

    private AlbumEdit Typed => new(
        Album, AlbumArtist, Artist, Genres, Year, TrackCount, Disc, DiscCount,
        Composers, Conductor, Grouping, Publisher, EncodedBy, Copyright, Comment, null, null);

    // Only what was changed, so the songs keep what they do not have alike.
    private AlbumEdit Changes()
    {
        var typed = Typed;
        return new AlbumEdit(
            Changed(original.Album, typed.Album), Changed(original.AlbumArtist, typed.AlbumArtist), Changed(original.Artist, typed.Artist),
            Changed(original.Genres, typed.Genres), Changed(original.Year, typed.Year), Changed(original.TrackCount, typed.TrackCount),
            Changed(original.Disc, typed.Disc), Changed(original.DiscCount, typed.DiscCount), Changed(original.Composers, typed.Composers),
            Changed(original.Conductor, typed.Conductor), Changed(original.Grouping, typed.Grouping), Changed(original.Publisher, typed.Publisher),
            Changed(original.EncodedBy, typed.EncodedBy), Changed(original.Copyright, typed.Copyright), Changed(original.Comment, typed.Comment),
            changedRating, artworkChanged ? Artwork ?? [] : null);

        static string? Changed(string? before, string? now) => before == now ? null : now;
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
            var edit = Changes();
            var changes = values.Where(pair => pair.Value.Change is not null).ToDictionary(pair => JsonNamingPolicy.CamelCase.ConvertName(pair.Key), pair => pair.Value.Change!);
            var songs = Songs.Select(row => row.Edit).OfType<AlbumSongEdit>().ToArray();
            var changesAll = edit != new AlbumEdit(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null) || changes.Count > 0;
            // Songs that nothing changes in are left out, so their files are not opened.
            var paths = changesAll ? Songs.Where(row => row.Song.IsKnown).Select(row => row.Song.Path).ToArray() : songs.Select(song => song.Path).ToArray();
            var (success, error) = paths.Length == 0 ? (true, null) : await saveAsync(new AlbumUpdate(paths, edit, songs, changes));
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
    internal static AlbumFiles Of(IReadOnlyList<AlbumSong> songs, string length)
    {
        var files = songs.Select(song => new FileInfo(song.Path)).Where(file => file.Exists).ToArray();
        var folders = songs.Select(song => Path.GetDirectoryName(song.Path) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var types = songs.Select(song => Path.GetExtension(song.Path).TrimStart('.').ToUpperInvariant()).Distinct().Order();
        var kbps = songs.Select(song => song.Kbps).Where(rate => rate > 0).ToArray();
        return new AlbumFiles(
            folders.Length == 1 ? folders[0] : CommonFolder(folders),
            AlbumPropertiesViewModel.CountText(songs.Count),
            string.Join(", ", types),
            files.Length > 0 ? MediaTagService.FormatFileSize(files.Sum(file => file.Length)) : "",
            length,
            kbps.Length == 0 ? "" : kbps.Min() == kbps.Max() ? $"{kbps[0]} kbps" : $"{kbps.Min()}–{kbps.Max()} kbps",
            files.Length > 0 ? files.Min(file => file.CreationTime).ToString("g", CultureInfo.CurrentCulture) : "",
            files.Length > 0 ? files.Max(file => file.LastWriteTime).ToString("g", CultureInfo.CurrentCulture) : "");
    }

    // The folder that holds the folders of the discs.
    private static string CommonFolder(string[] folders)
    {
        var common = folders[0];
        while (common.Length > 0 && !folders.All(folder => (folder + '\\').StartsWith(common.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)))
            common = Path.GetDirectoryName(common) ?? "";
        return common.Length > 0 ? common : ResourceStrings.Get("Album_Several_Folders");
    }
}
