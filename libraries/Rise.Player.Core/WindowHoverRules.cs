using Rise.Library.Native;

namespace Rise.App.Player;

public static class WindowHoverRules
{
    public static bool IsInside(int pointX, int pointY, int left, int top, int right, int bottom) =>
        RiseCoreNative.WindowHoverIsInside(pointX, pointY, left, top, right, bottom);

    public static bool IsWithinLeaveGrace(long leftTimestamp, long now, long graceTicks) =>
        RiseCoreNative.WindowHoverWithinLeaveGrace(leftTimestamp, now, graceTicks);
}
