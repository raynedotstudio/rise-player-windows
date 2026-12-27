using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>A song in the list of an album's properties.</summary>
public sealed partial class AlbumSongRow(AlbumSong song) : ObservableObject
{
    public AlbumSong Song { get; private set; } = song;
    public string Duration { get; } = MediaText.Time(song.DurationMs);

    [ObservableProperty] public partial string Track { get; set; } = NumberText(song.Track);
    [ObservableProperty] public partial string Title { get; set; } = song.Title;

    /// <summary>What the user changed. Null when nothing.</summary>
    public AlbumSongEdit? Edit
    {
        get
        {
            var title = Title == Song.Title ? null : Title;
            var track = Track == NumberText(Song.Track) ? null : Track;
            return title is null && track is null ? null : new AlbumSongEdit(Song.Path, title, track);
        }
    }

    /// <summary>Shows what the file has now. What the user typed here stays.</summary>
    public void Refresh(AlbumSong now)
    {
        var (title, track) = Edit is { } edit ? (edit.Title, edit.Track) : (null, null);
        Song = now;
        Title = title ?? now.Title;
        Track = track ?? NumberText(now.Track);
    }

    internal static string NumberText(uint number) => number > 0 ? number.ToString(CultureInfo.InvariantCulture) : "";
}

public sealed partial class AlbumPropertiesViewModel : ObservableObject, IPropertiesEditor
{
    private readonly AmmHostServices host;
    private readonly Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync;
    private readonly Func<string, Task> openSong;
    private readonly HashSet<string> mixed;
    private readonly AlbumEdit original;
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
        var length = MediaText.Time(album.Songs.Sum(song => song.DurationMs));
        HeaderSubtitle = MediaText.Join(CountText(Songs.Count), length);
        Files = AlbumFiles.Of(album.Songs, length);
    }

    public IReadOnlyList<AlbumSongRow> Songs { get; }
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

    /// <summary>Shown in an empty field whose songs do not have the same.</summary>
    public string PlaceholderFor(string property) => mixed.Contains(property) ? ResourceStrings.Get("Album_Mixed") : "";

    public void ChangeRating(double value) => changedRating = value;

    /// <summary>Gives the songs of each disc the numbers from 1, in the order they are shown.</summary>
    public void NumberSongs()
    {
        foreach (var disc in Songs.Where(row => row.Song.IsKnown).GroupBy(row => row.Song.Disc))
        {
            var number = 0;
            foreach (var row in disc) row.Track = (++number).ToString(CultureInfo.InvariantCulture);
        }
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
            var songs = Songs.Select(row => row.Edit).OfType<AlbumSongEdit>().ToArray();
            var changesAll = edit != new AlbumEdit(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
            // Songs that nothing changes in are left out, so their files are not opened.
            var paths = changesAll ? Songs.Where(row => row.Song.IsKnown).Select(row => row.Song.Path).ToArray() : songs.Select(song => song.Path).ToArray();
            var (success, error) = paths.Length == 0 ? (true, null) : await saveAsync(new AlbumUpdate(paths, edit, songs));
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
