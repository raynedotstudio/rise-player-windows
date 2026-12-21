using Rise.Library.Native;

namespace Rise.App.Player;

// Computes the MusicBrainz disc ID from the audio track offsets in the table of contents.
// Delegates SHA-1 + Base64 computation to the native Rust core (`rise_core`).
public static class CdDiscId
{
    public static string Compute(CdToc toc)
    {
        if (toc.Tracks.Count == 0) return "";
        var numbers = new int[toc.Tracks.Count];
        var lbas = new int[toc.Tracks.Count];
        var isAudio = new byte[toc.Tracks.Count];
        for (var i = 0; i < toc.Tracks.Count; i++)
        {
            numbers[i] = toc.Tracks[i].Number;
            lbas[i] = toc.Tracks[i].StartLba;
            isAudio[i] = toc.Tracks[i].IsAudio ? (byte)1 : (byte)0;
        }
        return RiseCoreNative.ComputeCdDiscId(toc.LeadOutLba, numbers, lbas, isAudio);
    }
}
