using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The sizes the streaming services have their covers in.</summary>
public static class CoverSizes
{
    /// <summary>The address of <paramref name="cover"/> in the smallest size that fills <paramref name="pixels"/>.</summary>
    public static Uri Fit(Uri cover, int pixels) =>
        !cover.IsFile && Ask("streaming.coverOfSize", With("url", cover.AbsoluteUri).Add("pixels", pixels), Json.String) is { } fitting
            ? new Uri(fitting)
            : cover;
}
