using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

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
    public static CdDiscNames For(IEnumerable<int> numbers, CdTextInfo text, CdLookupRelease? release, CdDiscNames unknown) =>
        Ask("cd.nameDisc", With("numbers", numbers.ToArray(), Json.Int32Array)
            .Add("text", new CdTextDto(text.Title, text.Artist, [.. text.Tracks.Select(track => new CdTextTrackDto(track.Key, track.Value.Title, track.Value.Artist))]), Json.CdTextDto)
            .Add("release", release, Json.CdLookupRelease!)
            .Add("unknown", unknown, Json.CdDiscNames), Json.CdDiscNames)!;
}
