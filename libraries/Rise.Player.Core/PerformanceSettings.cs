using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// How much the app gives up to save memory and processor time. The plans are in
/// <c>rise-player-core/rise-core/src/settings/performance.rs</c>, which also says what each member means.
/// </summary>
public sealed record PerformanceSettings(
    string Name, bool ClosesPages, int PagesKept, int PageCloseDelayMs, bool RestsLists, int ListRestDelayMs,
    long CoverPixelsKept, bool OffersPages, bool TrimsFullyInFront, bool PlaysMotionArt)
{
    /// <summary>How long a page that was left stays open.</summary>
    public TimeSpan PageCloseDelay => TimeSpan.FromMilliseconds(PageCloseDelayMs);

    /// <summary>How long a list out of sight keeps its rows and cards.</summary>
    public TimeSpan ListRestDelay => TimeSpan.FromMilliseconds(ListRestDelayMs);

    /// <summary>The plan the listener chose, or else the one that suits the memory of this computer.</summary>
    public static PerformanceSettings For(string choice) => Ask("settings.performance", With("choice", choice), Json.PerformanceSettings)!;
}
