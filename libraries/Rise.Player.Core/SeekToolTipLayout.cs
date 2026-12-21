namespace Rise.App.Player;

public readonly record struct SeekToolTipPosition(double Left, double Top);

// Places the seek preview tooltip above the slider, kept inside the window with an 8 px margin.
public static class SeekToolTipLayout
{
    private const double Margin = 8;
    private const double Gap = 6;

    public static SeekToolTipPosition Place(double sliderOriginX, double sliderOriginY, double sliderX, double tipWidth, double tipHeight, double windowWidth)
    {
        var left = Math.Clamp(sliderOriginX + sliderX - tipWidth / 2, Margin, Math.Max(Margin, windowWidth - tipWidth - Margin));
        var top = Math.Max(Margin, sliderOriginY - tipHeight - Gap);
        return new SeekToolTipPosition(left, top);
    }
}
