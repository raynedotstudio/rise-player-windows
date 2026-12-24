using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>How a pasted link was recognised.</summary>
public enum StreamingLinkService { AppleMusic, Spotify }

/// <summary>
/// A recognised streaming link. For Apple Music, <see cref="Id"/> is the iTunes lookup id (null
/// when the link has none); for Spotify, <see cref="SpotifyKind"/> is track, album, artist or playlist.
/// </summary>
public sealed record StreamingLink(StreamingLinkService Service, string? Id, string? SpotifyKind);

/// <summary>Streaming links and YouTube matching. Networking stays in the caller.</summary>
public static class RiseStreaming
{
    /// <summary>Recognises an Apple Music or Spotify link, or returns null.</summary>
    public static StreamingLink? ParseLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        Check(RiseNative.rise_streaming_parse_link(url, out var json));
        var link = TakeJson(json, RiseJsonContext.Default.StreamingLinkDto);
        return link switch
        {
            null => null,
            { Service: "appleMusic" } => new StreamingLink(StreamingLinkService.AppleMusic, link.LookupId, null),
            { Service: "spotify" } => new StreamingLink(StreamingLinkService.Spotify, link.Id, link.Kind),
            _ => null,
        };
    }
}

/// <summary>Audio CD identification.</summary>
public static class RiseCd
{
    /// <summary>Reads the buffer from <c>IOCTL_CDROM_READ_TOC</c>; null when it is not a valid table of contents.</summary>
    public static unsafe CdTocDto? ParseToc(ReadOnlySpan<byte> data)
    {
        fixed (byte* bytes = data)
        {
            var status = RiseNative.rise_cd_parse_toc(bytes, (nuint)data.Length, out var json);
            if (status == RiseStatus.Parse) return null;
            Check(status);
            return TakeJson(json, RiseJsonContext.Default.CdTocDto);
        }
    }

    /// <summary>Decodes the CD-TEXT packs from <c>IOCTL_CDROM_READ_TOC_EX</c>.</summary>
    public static unsafe CdTextDto ParseText(ReadOnlySpan<byte> packs)
    {
        fixed (byte* bytes = packs)
        {
            Check(RiseNative.rise_cd_parse_text(bytes, (nuint)packs.Length, out var json));
            return TakeJson(json, RiseJsonContext.Default.CdTextDto);
        }
    }

    /// <summary>The MusicBrainz disc ID for a table of contents, or "" when it has no audio tracks.</summary>
    public static string MusicBrainzDiscId(int firstTrack, int lastTrack, int leadOutLba,
        IEnumerable<(int Number, int StartLba, int SectorCount, bool IsAudio)> tracks)
    {
        var toc = new CdTocDto(firstTrack, lastTrack, leadOutLba,
            tracks.Select(t => new CdTocTrackDto(t.Number, t.StartLba, t.SectorCount, t.IsAudio)).ToArray());
        Check(RiseNative.rise_cd_musicbrainz_disc_id(Json(toc, RiseJsonContext.Default.CdTocDto), out var id));
        return TakeString(id);
    }
}

/// <summary>Repeat-mode rules. Modes are 0 = off, 1 = all, 2 = one.</summary>
public static class RiseRepeat
{
    public static byte Next(byte current, bool queueHasMultiple)
    {
        Check(RiseNative.rise_repeat_mode_next(current, queueHasMultiple, out var next));
        return next;
    }
}
