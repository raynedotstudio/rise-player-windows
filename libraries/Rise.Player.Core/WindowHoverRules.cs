namespace Rise.App.Player;

// Decides whether the pointer counts as being over the player window, from screen-space coordinates.
public static class WindowHoverRules
{
    public static bool IsInside(int pointX, int pointY, int left, int top, int right, int bottom) =>
        pointX >= left && pointX < right && pointY >= top && pointY < bottom;

    // Controls stay revealed for a short grace period after the pointer leaves, so they do not flicker at the edge.
    public static bool IsWithinLeaveGrace(long leftTimestamp, long now, long graceTicks) =>
        leftTimestamp != 0 && now - leftTimestamp < graceTicks;
}
