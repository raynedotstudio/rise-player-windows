using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>The plan in force for saving memory and processor time, which the listener chooses in the settings.</summary>
internal static class PerformancePlan
{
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

    /// <summary>It may change at any time.</summary>
    internal static PerformanceSettings Current { get; private set; }

    private static PerformanceSettings Read() => PerformanceSettings.For(PlayerSettingsStore.Instance.Choice(SettingKey.AppPerformance));
}
