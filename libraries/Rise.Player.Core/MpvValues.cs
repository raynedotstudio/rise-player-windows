using System.Globalization;
using Rise.Library.Native;

namespace Rise.App.Player;

// Parsing and formatting for the string values mpv uses for properties such as mute and speed.
public static class MpvValues
{
    public static bool IsEnabled(string value) => RiseCoreNative.MpvIsEnabled(value);

    public static string ToFlag(bool enabled) => enabled ? "yes" : "no";

    public static double ParsePositive(string value) => RiseCoreNative.MpvParsePositive(value);

    public static bool TryParseFinite(string value, out double parsed) => RiseCoreNative.MpvTryParseFinite(value, out parsed);

    public static string FormatSpeed(double speed) => speed.ToString("0.##", CultureInfo.InvariantCulture);

    public static string FormatDelay(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
}
