using System;
using Microsoft.UI.Input;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Rise.App.Player;

/// <summary>Tells whether a click on a song plays it, as the listener can ask for two.</summary>
internal static class SongClicks
{
    private static readonly UISettings System = new();
    private static WeakReference<object>? last;
    private static long lastAt;

    /// <summary>Asked by a list for each click on <paramref name="song"/>. A list raises one for each half of a double click.</summary>
    internal static bool Plays(object song)
    {
        if (!PlayerSettingsStore.Instance.IsOn(SettingKey.HubDoubleClickPlays) || IsDown(VirtualKey.Enter) || IsDown(VirtualKey.Space)) return true;
        var now = Environment.TickCount64;
        var isSecond = last is not null && last.TryGetTarget(out var before) && ReferenceEquals(before, song) && now - lastAt <= System.DoubleClickTime;
        last = isSecond ? null : new WeakReference<object>(song);
        lastAt = now;
        return isSecond;
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
