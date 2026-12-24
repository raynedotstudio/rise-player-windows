using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

// Builds the mpv video filter string from the user's colour and deinterlace settings.
public static class VideoFilterChain
{
    // Adjustments are sent as an eq filter, skipping any that are zero. Deinterlacing is appended as yadif.
    public static string Build(IReadOnlyDictionary<string, double> adjustments, bool deinterlace) =>
        Ask("playback.videoFilters", With("adjustments", adjustments.ToDictionary(), Json.DictionaryStringDouble).Add("deinterlace", deinterlace), Json.String)!;
}
