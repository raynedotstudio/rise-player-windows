using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A format CDs can be copied to.</summary>
public sealed record CdRipFormat(string Name, bool IsLossless)
{
    /// <summary>The format of this name, or else the usual one.</summary>
    public static CdRipFormat Of(string? name) => Ask("cd.format", With("name", name ?? ""), Json.CdRipFormat)!;
}

/// <summary>How to encode a CD's tracks, and the file name for each. The formats have FFmpeg's names.</summary>
public sealed record CdRipPlan(string Container, string AudioCodec, bool IsLossless, int Kbps, string[] Files)
{
    public static CdRipPlan For(IEnumerable<(int Number, string Title)> tracks, string format, int kbps) =>
        Ask("cd.ripPlan", With("format", format).Add("kbps", Math.Max(0, kbps))
            .Add("tracks", tracks.Select(track => new CdRipTrackDto(track.Number, track.Title)).ToArray(), Json.CdRipTrackDtoArray), Json.CdRipPlan)!;
}

internal sealed record CdRipTrackDto(int Number, string Title);
