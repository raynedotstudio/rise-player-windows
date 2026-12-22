namespace Rise.App.Player;

/// <summary>How wide the media bar's picture is, so a cover, a film and a phone video each show whole.</summary>
public static class MediaCardShape
{
    // A little wider than a cinema film, and a phone held upright.
    private const double Widest = 2.4;
    private const double Tallest = 9.0 / 16.0;

    // Covers are often a few pixels off square; the card should not twitch between songs for that.
    private const double SquareTolerance = 0.06;

    /// <summary>The most of the bar's width the picture may take, so the title and controls keep their room.</summary>
    private const double LargestShare = 0.36;

    /// <param name="height">The card's height, which never changes.</param>
    /// <param name="aspect">The picture's width over its height; zero or less when it is not known.</param>
    /// <param name="barWidth">The width of the whole bar; zero before it has been laid out.</param>
    public static double Width(double height, double aspect, double barWidth)
    {
        if (!double.IsFinite(aspect) || aspect <= 0 || Math.Abs(aspect - 1) <= SquareTolerance) return height;
        var width = height * Math.Clamp(aspect, Tallest, Widest);
        return barWidth > 0 ? Math.Min(width, Math.Max(height, barWidth * LargestShare)) : width;
    }
}
