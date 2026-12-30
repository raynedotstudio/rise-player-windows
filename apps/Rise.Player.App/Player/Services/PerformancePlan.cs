using System;
using System.Runtime.InteropServices;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>
/// How much the app gives up to save memory and processor time, which the listener chooses in the settings. Until then it
/// follows how much memory the PC has. What is off screen is made again when it is next shown, so saving more can be felt.
/// </summary>
internal sealed record PerformancePlan
{
    private const string AggressiveChoice = "Aggressive";
    private const string BalancedChoice = "Balanced";
    private const string MaximumChoice = "Maximum";

    // In gigabytes. A PC with exactly this much is balanced.
    private const ulong LittleMemory = 8;
    private const ulong PlentyOfMemory = 18;

    private static readonly PerformancePlan Aggressive = new()
    {
        Name = AggressiveChoice,
        PagesKept = 0,
        PageCloseDelay = TimeSpan.FromSeconds(6),
        ListRestDelay = TimeSpan.FromSeconds(6),
        CoverPixelsKept = 2_000_000,
        TrimsFullyInFront = true,
        PlaysMotionArt = false,
    };

    private static readonly PerformancePlan Balanced = new() { Name = BalancedChoice };

    private static readonly PerformancePlan Maximum = new()
    {
        Name = MaximumChoice,
        ClosesPages = false,
        RestsLists = false,
        CoverPixelsKept = 24_000_000,
        OffersPages = false,
    };

    static PerformancePlan()
    {
        Current = Read();
        PlayerSettingsStore.Instance.Changed += key =>
        {
            if (key != SettingKey.AppPerformance) return;
            Current = Read();
            MemoryTrimmer.TrimSoon();
        };
    }

    /// <summary>The plan in force. It may change at any time.</summary>
    internal static PerformancePlan Current { get; private set; }

    /// <summary>What the settings file calls this plan.</summary>
    internal required string Name { get; init; }

    /// <summary>Whether a page is closed some time after it is left.</summary>
    internal bool ClosesPages { get; init; } = true;

    /// <summary>How many of the last pages stay open for longer, so that going between them is instant.</summary>
    internal int PagesKept { get; init; } = 3;

    internal TimeSpan PageCloseDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Whether lists out of sight let go of their rows and cards.</summary>
    internal bool RestsLists { get; init; } = true;

    internal TimeSpan ListRestDelay { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>How many pixels of covers that left the screen are kept, at 4 bytes each.</summary>
    internal long CoverPixelsKept { get; init; } = 4_000_000;

    /// <summary>
    /// Whether Windows is offered what the app has not used lately when another app comes to the front. Memory that nothing
    /// uses any more is always given back.
    /// </summary>
    internal bool OffersPages { get; init; } = true;

    /// <summary>Whether all of it is given back while the app is in front too, where that can be felt.</summary>
    internal bool TrimsFullyInFront { get; init; }

    /// <summary>Whether album and artist pages show moving pictures rather than still ones.</summary>
    internal bool PlaysMotionArt { get; init; } = true;

    private static PerformancePlan Read() => PlayerSettingsStore.Instance.Choice(SettingKey.AppPerformance) switch
    {
        AggressiveChoice => Aggressive,
        BalancedChoice => Balanced,
        MaximumChoice => Maximum,
        _ => ForThisPc(),
    };

    // What is installed rather than what Windows can use, which on a PC sold with 8 GB is a little less.
    private static PerformancePlan ForThisPc()
    {
        if (!GetPhysicallyInstalledSystemMemory(out var kilobytes)) return Balanced;
        return kilobytes < LittleMemory * 1024 * 1024 ? Aggressive
            : kilobytes > PlentyOfMemory * 1024 * 1024 ? Maximum
            : Balanced;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
}
