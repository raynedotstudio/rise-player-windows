using Rise.Library.Native;

namespace Rise.App.Player;

public sealed record CdTextTrack(string Title, string Artist);

// Text stored in the CD-TEXT packs. Track number 0 identifies the disc-level title and artist.
public sealed record CdTextInfo(string Title, string Artist, IReadOnlyDictionary<int, CdTextTrack> Tracks)
{
    public static CdTextInfo Empty { get; } = new("", "", new Dictionary<int, CdTextTrack>());
}

// Decodes CD-TEXT packs (18 bytes each) as returned by IOCTL_CDROM_READ_TOC_EX with CD-TEXT format.
public static class CdTextParser
{
    public static CdTextInfo Parse(ReadOnlySpan<byte> packs)
    {
        var text = RiseCd.ParseText(packs);
        if (text is { Title: "", Artist: "", Tracks: [] }) return CdTextInfo.Empty;
        return new CdTextInfo(text.Title, text.Artist, text.Tracks.ToDictionary(track => track.TrackNumber, track => new CdTextTrack(track.Title, track.Artist)));
    }
}
