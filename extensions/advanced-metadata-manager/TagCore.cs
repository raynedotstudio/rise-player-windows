using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Amm;

/// <summary>The metadata of a file. Lists are joined with "; ", and numbers are 0 when there is none.</summary>
public sealed record TagDetails(
    string Title,
    string Subtitle,
    string Artist,
    string Album,
    string AlbumArtist,
    string Composers,
    string Conductor,
    string Genres,
    string Grouping,
    string Copyright,
    string Comment,
    string Lyrics,
    uint Year,
    uint Track,
    uint TrackCount,
    uint Disc,
    uint DiscCount,
    uint BeatsPerMinute,
    double? Rating,
    byte[]? Artwork,
    long DurationMs,
    int Kbps,
    int Width,
    int Height,
    string Description = "",
    string Directors = "",
    string Producers = "",
    string Writers = "",
    string Publisher = "",
    string EncodedBy = "",
    string AgeRating = "",
    string Keywords = "",
    string Show = "",
    string Network = "",
    uint Season = 0,
    uint Episode = 0);

/// <summary>What the window of a file shows.</summary>
/// <param name="Kind"><c>FLAC</c>. Blank for a stream.</param>
/// <param name="Bytes">Null, like the dates in Unix milliseconds, when it is no file.</param>
public sealed record ShownFile(
    TagDetails Details, bool IsLocal, bool HoldsLyrics, string FileName, string Kind, string Folder, long? Bytes, long? CreatedMs, long? ModifiedMs);

/// <summary>A row of a list of values.</summary>
public sealed record TypedValue(string? Original, string Text, bool IsForAll);

/// <summary>A format to convert to (<c>rise-player-core/rise-core/src/convert.rs</c>).</summary>
/// <param name="Name">The end of the name of its text.</param>
public sealed record ConvertChoice(
    string Name, string Extension, string ContainerFormat, string VideoCodec, string AudioCodec, bool IsVideoOutput, bool IsLossless);

/// <summary>
/// The editing of tags the player shares with its macOS and Linux versions (<c>rise-player-core/rise-core/src/media/details</c>).
/// It knows the usual sound and video files, and only touches what an edit changes.
/// </summary>
public sealed class TagCore(IExtensionHost host)
{
    // For rules that are needed while the user types. They read no file.
    private readonly Func<string, JsonElement, string, JsonElement?> now =
        host.Take("core.now") as Func<string, JsonElement, string, JsonElement?> ?? throw new InvalidOperationException("The player is too old for this extension.");

    /// <summary>Always gives something: for a file that cannot be read, what the player knows.</summary>
    public async Task<ShownFile> ShownAsync(MediaTagInput item) => (await CallAsync("tags.shown", new
    {
        item = new
        {
            path = item.PathOrEmpty,
            title = item.TitleOrEmpty,
            artist = item.ArtistOrEmpty,
            album = item.AlbumOrEmpty,
            lyrics = item.FallbackLyricsOrEmpty,
            item.IsVideo,
            item.IsStream,
            hasArtwork = item.AlbumArt is { Length: > 0 },
        },
    }).ConfigureAwait(false))!.Value.Deserialize<ShownFile>(AmmJson.Options)!;

    /// <summary>False, with the file as it was, when the core cannot write this kind of file. Throws when writing fails.</summary>
    public async Task<bool> SaveAsync(MediaTagUpdate change) => IsTrue(await CallAsync("tags.save", new { change }).ConfigureAwait(false));

    /// <summary>Only what is not as before.</summary>
    public TagEdit Changes(TagEdit now, TagEdit before) => Ask<TagEdit>("tags.changes", new { now, before })!;

    /// <summary>The separate values in the text of a field.</summary>
    /// <param name="saved">The text as the file has it, whose lists are only separated by ";".</param>
    public string[] ValuesIn(string text, string saved) => Ask<string[]>("tags.values", new { text, saved })!;

    /// <summary>The text of a field with these values.</summary>
    public string TextOf(IEnumerable<string> values) => Ask<string>("tags.textOf", new { values })!;

    /// <summary>What to do with the values the songs had. Null when nothing.</summary>
    public ValueChange? ChangeOf(IEnumerable<string> had, IEnumerable<TypedValue> rows) => Ask<ValueChange>("tags.valueChange", new { had, rows });

    /// <summary>Where songs are once they were put in another order.</summary>
    public SongPlace[] Number(IEnumerable<NumberedSong> songs, IEnumerable<SongLine> lines) => Ask<SongPlace[]>("tags.number", new
    {
        songs,
        lines = lines.Select(line => line.Disc is { } disc ? new Dictionary<string, long> { ["disc"] = disc } : new() { ["song"] = line.Song!.Value }),
    })!;

    /// <summary>What to write. Files in which nothing changes are left out.</summary>
    public AlbumUpdate UpdateOf(TagEdit edit, IReadOnlyDictionary<string, ValueChange> values, IEnumerable<TypedSong> songs) =>
        Ask<AlbumUpdate>("tags.albumUpdate", new { edit, values, songs })!;

    /// <summary>The words of LRC text that have a time.</summary>
    public AmmLyricLine[] SungLines(string lyrics) => Ask<AmmLyricLine[]>("lyrics.sungLines", new { }, lyrics)!;

    public ConvertChoice[] Choices(bool isVideo) => Ask<ConvertChoice[]>("convert.choices", new { isVideo })!;

    /// <summary>Where to suggest a conversion goes, which is never over its source.</summary>
    public string Destination(string source, string extension, bool withSuffix) => Ask<string>("convert.destination", new { source, extension, withSuffix })!;

    /// <summary>The end of the name of its text.</summary>
    public string QualityName(int percent) => Ask<string>("convert.qualityName", new { percent })!;

    /// <summary>How long a conversion still takes; 0 when it is almost done, and null while that cannot be told.</summary>
    public long? SecondsLeft(TimeSpan elapsed, double percent) => Ask<long?>("convert.secondsLeft", new { elapsedMs = (long)elapsed.TotalMilliseconds, percent });

    public async Task<AlbumTags> ReadAlbumAsync(IReadOnlyList<string> paths) =>
        (await CallAsync("tags.readAlbum", new { paths }).ConfigureAwait(false))?.Deserialize<AlbumTags>(AmmJson.Options)
        ?? throw new InvalidOperationException("The player did not read the album.");

    /// <summary>Answers with the songs that could not be written.</summary>
    public async Task<IReadOnlyList<AlbumFailure>> WriteAlbumAsync(AlbumUpdate update) =>
        (await CallAsync("tags.writeAlbum", update).ConfigureAwait(false))?.Deserialize<AlbumFailure[]>(AmmJson.Options) ?? [];

    /// <summary>Null when the core does not know this kind of file.</summary>
    public async Task<EmbeddedSubtitles?> ReadSubtitlesAsync(string path) =>
        (await CallAsync("tracks.subtitles", new { path }).ConfigureAwait(false))?.Deserialize<EmbeddedSubtitles>(AmmJson.Options);

    /// <summary>Null when there are none in the file.</summary>
    public async Task<SubtitleFile?> CheckSubtitlesAsync(string path) =>
        (await CallAsync("tracks.checkSubtitles", new { path }).ConfigureAwait(false))?.Deserialize<SubtitleFile>(AmmJson.Options);

    public Task EditSubtitlesAsync(string path, SubtitleEdit edit) => CallAsync("tracks.editSubtitles", new { path, edit.Remove, edit.Add });

    /// <summary>The codes of the languages that subtitles can have.</summary>
    public async Task<IReadOnlyList<string>> ReadLanguagesAsync() =>
        (await CallAsync("tracks.languages", new { }).ConfigureAwait(false))?.Deserialize<string[]>(AmmJson.Options) ?? [];

    /// <summary>False, with the destination as it was, when the core cannot do this with either file.</summary>
    public async Task<bool> CopyAsync(string source, string destination) =>
        IsTrue(await CallAsync("tags.copy", new { source, destination }).ConfigureAwait(false));

    private Task<JsonElement?> CallAsync(string method, object args) =>
        host.Request("core.call", JsonSerializer.SerializeToElement(new { method, args }, AmmJson.Options));

    private T? Ask<T>(string method, object args, string body = "") =>
        now(method, JsonSerializer.SerializeToElement(args, AmmJson.Options), body) is { } answer ? answer.Deserialize<T>(AmmJson.Options) : default;

    private static bool IsTrue(JsonElement? answer) => answer is { ValueKind: JsonValueKind.True };
}
