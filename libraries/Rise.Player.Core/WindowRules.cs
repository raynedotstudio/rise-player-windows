using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

internal sealed record WindowSize(int Width, int Height);

internal enum NoticeKind { Error, Status, Restart, Resume, Reading }

/// <param name="IsTimed">It goes away by itself, and shows how long it still has.</param>
internal sealed record ShownNotice(NoticeKind Kind, bool IsTimed);

/// <summary>What there is to tell.</summary>
/// <param name="Seconds">How long a notice stays; 0 is until it is closed.</param>
internal sealed record PlayerNews(bool HasError, bool HasStatus, bool NeedsRestart, bool CanResume, bool IsReading, int Seconds);

/// <summary>What the player's window does by itself, as the settings have it.</summary>
internal static class WindowRules
{
    /// <summary>The notices to show, from the top.</summary>
    internal static ShownNotice[] Notices(PlayerNews news) => Ask("notices.shown", With("news", news, Json.PlayerNews), Json.ShownNoticeArray)!;

    /// <summary>Whether what plays is paused while the window is minimised.</summary>
    internal static bool PausesMinimised(string when, bool isVideo) =>
        Ask("window.pausesMinimised", With("when", when).Add("isVideo", isVideo), Json.Boolean);

    /// <summary>The size of the window for a video. Null when it stays as it is.</summary>
    /// <param name="room">What the screen has for windows.</param>
    /// <param name="frame">What the window has around its contents.</param>
    internal static WindowSize? SizeForVideo(string when, bool isFirst, WindowSize video, WindowSize room, WindowSize frame) =>
        Ask("window.sizeForVideo", With("when", when).Add("isFirst", isFirst)
            .Add("video", video, Json.WindowSize).Add("room", room, Json.WindowSize).Add("frame", frame, Json.WindowSize), Json.WindowSize);
}
