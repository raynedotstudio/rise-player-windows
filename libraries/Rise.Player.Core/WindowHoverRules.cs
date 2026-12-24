namespace Rise.App.Player;

// Decides whether the pointer counts as being over the player window, from screen-space coordinates.
public static class WindowHoverRules
{
    public static bool IsInside(int pointX, int pointY, int left, int top, int right, int bottom) =>
        pointX >= left && pointX < right && pointY >= top && pointY < bottom;
}
