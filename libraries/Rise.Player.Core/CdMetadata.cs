using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What a disc says about a track; empty where it says nothing.</summary>
public sealed record CdTextTrack(int TrackNumber, string Title, string Artist);

/// <summary>The names stored on a disc itself; empty where it has none.</summary>
public sealed record CdText(string Title, string Artist, IReadOnlyList<CdTextTrack> Tracks);

/// <summary>A track that can be played, and the address to play it by.</summary>
public sealed record CdTrack(int Number, TimeSpan Duration, string Path);

/// <summary>The audio CD in a drive. One with only data on it has no tracks.</summary>
/// <param name="DiscId">What MusicBrainz knows the disc by.</param>
public sealed record CdContents(string DiscId, CdText Text, IReadOnlyList<CdTrack> Tracks)
{
    /// <summary>Reads the disc, which takes a few seconds.</summary>
    /// <exception cref="RiseCoreException">There is no disc in the drive, or it cannot be read.</exception>
    public static CdContents Read(string drive) => Ask("cd.read", With("device", drive), Json.CdContents)!;
}

/// <summary>What a disc holds.</summary>
public enum DiscKind
{
    /// <summary>It has sound, and maybe data too.</summary>
    AudioCd,
    Dvd,
    BluRay,
    /// <summary>Files, or something the player does not know.</summary>
    Data,
}

/// <summary>A drive for discs.</summary>
/// <param name="Disc">Null while there is no disc in it, or while it is still spinning up.</param>
public sealed record OpticalDrive(string Name, DiscKind? Disc)
{
    /// <summary>The drives of this computer. Asking can wait for a disc to spin up.</summary>
    public static IReadOnlyList<OpticalDrive> All() => Ask("cd.drives", new RiseArguments(), Json.OpticalDriveArray)!;
}

public sealed record CdLookupTrack(string Title, string Artist);

public sealed record CdLookupRelease(string ReleaseId, string Title, string Artist, string Genre, uint Year,
    IReadOnlyList<CdLookupTrack> Tracks, bool HasFrontArt);

/// <summary>What to call a disc and its tracks.</summary>
public sealed record CdDiscNames(string Title, string Artist, IReadOnlyList<CdLookupTrack> Tracks)
{
    /// <summary>
    /// Names a disc with these track numbers: by the text on the disc itself, then the release it was looked up as, then
    /// <paramref name="unknown"/>, the words for a disc nobody knows.
    /// </summary>
    public static CdDiscNames For(IEnumerable<int> numbers, CdText text, CdLookupRelease? release, CdDiscNames unknown) =>
        Ask("cd.nameDisc", With("numbers", numbers.ToArray(), Json.Int32Array)
            .Add("text", text, Json.CdText)
            .Add("release", release, Json.CdLookupRelease!)
            .Add("unknown", unknown, Json.CdDiscNames), Json.CdDiscNames)!;
}
