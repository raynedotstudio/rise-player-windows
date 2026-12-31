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

/// <summary>The discs that can be played.</summary>
/// <param name="AudioCd">The drive with an audio CD in it.</param>
/// <param name="Video">The address of the DVD or Blu-ray in a drive.</param>
/// <param name="HasDrive">There is a drive to put one in.</param>
/// <param name="IsBluRay">The video disc is a Blu-ray.</param>
public sealed record InsertedDiscs(string? AudioCd, string? Video, bool HasDrive, bool IsBluRay = false)
{
    /// <summary>Looks in all drives, which can wait for a disc to spin up.</summary>
    public static InsertedDiscs Find() => Ask("cd.inserted", new RiseArguments(), Json.InsertedDiscs)!;

    /// <summary>Opens a drive to take its disc out. What plays from it has to be closed first.</summary>
    /// <exception cref="RiseCoreException">The drive did not open.</exception>
    public static void Eject(string drive) => Ask("cd.eject", With("device", drive), Json.String);

    /// <summary>
    /// Waits for a disc to be put in, and gives what <see cref="Video"/> or <see cref="AudioCd"/> would. Null when it is cancelled.
    /// </summary>
    public static async Task<string?> WaitAsync(StreamingClient client, bool isVideo, CancellationToken cancellationToken)
    {
        try
        {
            return await client.AskAsync("waitForDisc", new RiseArguments().Add("isVideo", isVideo), Json.String, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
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
