using Rise.Library.Native;

namespace Rise.App.Player;

public readonly record struct SeekToolTipPosition(double Left, double Top);

public static class SeekToolTipLayout
{
    public static SeekToolTipPosition Place(double sliderOriginX, double sliderOriginY, double sliderX, double tipWidth, double tipHeight, double windowWidth)
    {
        var pos = RiseCoreNative.PlaceSeekToolTip(sliderOriginX, sliderOriginY, sliderX, tipWidth, tipHeight, windowWidth);
        return new SeekToolTipPosition(pos.Left, pos.Top);
    }
}
