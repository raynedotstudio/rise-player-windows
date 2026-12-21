using System.Linq;
using Rise.Library.Native;

namespace Rise.App.Player;

// Computes the MusicBrainz disc ID from the audio track offsets in the table of contents.
// Computed by the shared core, which also handles Enhanced CDs (a trailing data session).
public static class CdDiscId
{
    public static string Compute(CdToc toc) =>
        toc.Tracks.Count == 0
            ? ""
            : RiseCd.MusicBrainzDiscId(toc.FirstTrack, toc.LastTrack, toc.LeadOutLba,
                toc.Tracks.Select(t => (t.Number, t.StartLba, t.SectorCount, t.IsAudio)));
}
