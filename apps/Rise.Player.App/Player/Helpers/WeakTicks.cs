using System;
using Microsoft.UI.Dispatching;

namespace Rise.App.Player.Helpers;

/// <summary>
/// Timers for what comes and goes with a page. A timer holds its handler where .NET cannot see it, so a handler that
/// refers to the timer's owner in the usual way keeps the owner, and the page it is on, for good.
/// </summary>
internal static class WeakTicks
{
    /// <summary>Calls <paramref name="tick"/> with <paramref name="owner"/> for as long as something else keeps it. The
    /// delegate should be static, as whatever it captures is kept.</summary>
    internal static void OnTick<T>(this DispatcherQueueTimer timer, T owner, Action<T> tick) where T : class
    {
        var weak = new WeakReference<T>(owner);
        timer.Tick += (sender, _) =>
        {
            if (weak.TryGetTarget(out var alive)) tick(alive);
            else sender.Stop();
        };
    }

    /// <summary>Has a timer call <paramref name="tick"/> once, and then let go of all it refers to.</summary>
    internal static void Once(this DispatcherQueueTimer timer, Action tick)
    {
        timer.IsRepeating = false;
        timer.Tick += OnTicked;

        void OnTicked(DispatcherQueueTimer sender, object args)
        {
            sender.Tick -= OnTicked;
            tick();
        }
    }
}
