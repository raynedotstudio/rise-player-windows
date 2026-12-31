using System;
using System.Collections.Generic;

namespace Rise.App.Player.Services;

/// <summary>What the user searched for lately, newest first. Which are kept is up to the Rust core.</summary>
internal static class RecentSearches
{
    internal static IReadOnlyList<string> All
    {
        get
        {
            try { return PlayerSettingsStore.File.RecentSearches(); }
            catch (Exception ex)
            {
                AppLog.Append("settings.log", $"Could not read the recent searches: {ex}");
                return [];
            }
        }
    }

    internal static void Add(string search) => Change(() => PlayerSettingsStore.File.RecordSearch(search));

    /// <summary>Forgets one, or all of them for null.</summary>
    internal static void Remove(string? search) => Change(() => PlayerSettingsStore.File.ForgetSearch(search));

    private static void Change(Action change)
    {
        try { change(); }
        catch (Exception ex) { AppLog.Append("settings.log", $"Could not keep the recent searches: {ex}"); }
    }
}
