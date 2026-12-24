using Rise.Library.Native;

namespace Rise.App.Player;

// One physical track in the disc table of contents. Sector counts are derived from the next track or the lead-out.
public sealed record CdTocTrack(int Number, int StartLba, int SectorCount, bool IsAudio)
{
    public TimeSpan Duration => TimeSpan.FromTicks((long)Math.Round(SectorCount * (TimeSpan.TicksPerSecond / 75d)));
}

// The parsed CD table of contents. Used for durations, track boundaries and the MusicBrainz disc ID.
public sealed record CdToc(int FirstTrack, int LastTrack, int LeadOutLba, IReadOnlyList<CdTocTrack> Tracks)
{
    // Parses the buffer returned by IOCTL_CDROM_READ_TOC; null when it is not a valid table of contents.
    public static CdToc? TryParse(ReadOnlySpan<byte> data) => RiseCd.ParseToc(data) is { } toc
        ? new CdToc(toc.FirstTrack, toc.LastTrack, toc.LeadOutLba,
            Array.ConvertAll(toc.Tracks, track => new CdTocTrack(track.Number, track.StartLba, track.SectorCount, track.IsAudio)))
        : null;
}
