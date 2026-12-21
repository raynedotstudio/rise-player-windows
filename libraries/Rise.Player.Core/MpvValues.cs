using System.Globalization;

namespace Rise.App.Player;

// Parsing and formatting for the string values mpv uses for properties such as mute and speed.
public static class MpvValues
{
    // mpv reports flags as "yes"/"no" or "1"/"0"; anything else empty or "no" is off.
    public static bool IsEnabled(string value) => value != "no" && value != "0" && value.Length != 0;

    public static string ToFlag(bool enabled) => enabled ? "yes" : "no";

    // Accepts only finite, positive numbers, which is what speed and dimension properties need.
    public static double ParsePositive(string value)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) && parsed > 0
            ? parsed
            : 0;
    }

    // Parses any finite number, used for timing offsets where zero and negatives are valid.
    public static bool TryParseFinite(string value, out double parsed) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) && double.IsFinite(parsed);

    public static string FormatSpeed(double speed) => speed.ToString("0.##", CultureInfo.InvariantCulture);

    public static string FormatDelay(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
}
