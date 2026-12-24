using System;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

// Remembers where each file was left so it can be resumed later. The positions and their rules (which are
// worth keeping, how many, and how an opened file returns to one) live in the Rust core's settings file.
internal static class ResumeStore
{
    private static PlayerSettingsStore Settings => PlayerSettingsStore.Instance;

    internal static bool AutoResume => Settings.LoadAutoResume();

    internal static void SetAutoResume(bool enabled) => Settings.SaveAutoResume(enabled);

    // How a freshly opened file starts. Streams and discs have no lasting position, so they start from the beginning.
    internal static ResumeStart StartFor(string path) => Settings.LoadResumeStart(path);

    // Records the position for a file after a playback tick. The core decides whether anything is written.
    internal static void Update(string path, long positionMs, long durationMs) =>
        Settings.UpdateResumePosition(path, positionMs, durationMs);

    internal static void Clear(string path) => Settings.ClearResumePositions(path);

    // Forgets every stored position.
    internal static void ClearAll() => Settings.ClearResumePositions();
}
