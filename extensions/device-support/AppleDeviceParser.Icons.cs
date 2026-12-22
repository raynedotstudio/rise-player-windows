using System;

namespace Rise.DeviceSupport;

// Chooses the bundled picture for a device from its model, generation and colour.
public static partial class AppleDeviceParser
{
    public static string ResolveIconRelativePath(AppleDeviceHardwareInfo hardware)
    {
        var type = hardware.DeviceType.ToLowerInvariant();
        var gen = ExtractGenerationNumber(hardware.Generation);
        var color = NormalizeIconColor(hardware.Color);

        if (type.Contains("iphone"))
            return ResolveIphoneIconPath(hardware);

        if (type.Contains("ipad"))
            return ResolveIpadIconPath(hardware);

        if (type.Contains("touch"))
        {
            return gen switch
            {
                "7" => "ipod/Touch/ipod-touch-7-2.png",
                "6" => "ipod/Touch/ipod-touch-6-dadcdb.png",
                "5" => $"ipod/Touch/ipod-touch-5-{color.ToLowerInvariant()}.png",
                "4" => $"ipod/Touch/ipod-touch-4-{(color == "White" ? "white" : "black")}.png",
                "2" => "ipod/Touch/ipod-touch-2.png",
                _ => "ipod/Touch/ipod-touch.png",
            };
        }

        if (type.Contains("mini"))
            return $"ipod/Mini/iPodMini{(gen is "1" or "2" ? gen : "1")}-{color}.png";

        if (type.Contains("shuffle"))
            return gen == "1" ? "ipod/Shuffle/iPodShuffle1-White.png" : $"ipod/Shuffle/iPodShuffle{(gen is "2" or "3" or "4" ? gen : "2")}-{color}.png";

        if (type.Contains("nano"))
            return $"ipod/Nano/iPodNano{(gen is "1" or "2" or "3" or "4" or "5" or "6" or "7" ? gen : "4")}-{color}.png";

        if (type.Contains("classic"))
            return $"ipod/Classic/iPod6-7-{(color == "Black" ? "Black" : "Silver")}.png";

        if (type.Contains("photo"))
            return $"ipod/Classic/iPod4-color-{(color == "Black" ? "BlackRed" : "White")}.png";

        if (gen == "5")
            return $"ipod/Classic/iPod5-{(color == "Black" ? "Black" : "White")}.png";
        if (gen == "4")
            return $"ipod/Classic/iPod4-{(color == "Black" ? "BlackRed" : "White")}.png";
        if (gen == "3")
            return "ipod/Classic/iPod3.png";
        if (gen is "1" or "2")
            return "ipod/Classic/iPod1-2.png";

        return "iPodGeneric.png";
    }

    private static string ResolveIphoneIconPath(AppleDeviceHardwareInfo hardware)
    {
        var combined = $"{hardware.ModelNumber} {hardware.Generation} {hardware.BoardName}".ToLowerInvariant();
        var c = hardware.Color.ToLowerInvariant();

        if (combined.Contains("duo"))
            return c.Contains("black") || c.Contains("dark") ? "iphone/Standard/iphone-duo-9.png" : "iphone/Standard/iphone-duo-2.png";
        if (combined.Contains("iphone18,1") || combined.Contains("iphone18,2") || combined.Contains("17 pro"))
            return $"iphone/Pro/iphone-17-pro-{(c.Contains("orange") || c.Contains("gold") ? "8" : c.Contains("blue") || c.Contains("dark") || c.Contains("black") ? "9" : "2")}.png";
        if (combined.Contains("iphone18,3") || combined.Contains("iphone 17"))
            return "iphone/Standard/iphone-17-2.png";
        if (combined.Contains("iphone18,4") || combined.Contains("iphone air"))
            return $"iphone/Air/iphone-air-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : "1")}.png";
        if (combined.Contains("iphone18,5") || combined.Contains("17e"))
            return $"iphone/SE/iphone-17e-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("pink") ? "6" : "1")}.png";
        if (combined.Contains("iphone17,5") || combined.Contains("16e"))
            return $"iphone/SE/iphone-16-e-{(c.Contains("silver") || c.Contains("white") ? "2" : "1")}.png";
        if (combined.Contains("iphone17,1") || combined.Contains("iphone17,2") || combined.Contains("16 pro"))
            return $"iphone/Pro/iphone-16-pro-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("natural") ? "4" : c.Contains("desert") || c.Contains("gold") ? "5" : "1")}.png";
        if (combined.Contains("iphone17,3") || combined.Contains("iphone17,4") || combined.Contains("iphone 16"))
            return $"iphone/Standard/iphone-16-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("blue") || c.Contains("ultramarine") ? "4" : c.Contains("teal") || c.Contains("green") ? "12" : c.Contains("pink") ? "18" : "1")}.png";
        if (combined.Contains("iphone16,1") || combined.Contains("iphone16,2") || combined.Contains("15 pro"))
            return $"iphone/Pro/iphone-15-pro-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("blue") ? "5" : c.Contains("natural") ? "9" : "1")}.png";
        if (combined.Contains("iphone15,4") || combined.Contains("iphone15,5") || combined.Contains("iphone 15"))
            return $"iphone/Standard/iphone-15-{(c.Contains("blue") ? "4" : c.Contains("green") ? "7" : c.Contains("yellow") ? "9" : c.Contains("pink") ? "18" : "1")}.png";
        if (combined.Contains("iphone15,2") || combined.Contains("iphone15,3") || combined.Contains("14 pro"))
            return $"iphone/Pro/iphone-14-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("purple") ? "17" : "1")}.png";
        if (combined.Contains("iphone14,7") || combined.Contains("iphone14,8") || combined.Contains("iphone 14"))
            return $"iphone/Standard/iphone-14-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "6" : c.Contains("yellow") ? "9" : c.Contains("purple") ? "17" : "1")}.png";
        if (combined.Contains("iphone14,2") || combined.Contains("iphone14,3") || combined.Contains("13 pro"))
            return $"iphone/Pro/iphone-13-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone14,4") || combined.Contains("13 mini"))
            return $"iphone/Mini/iphone-13-mini-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "4" : c.Contains("pink") ? "6" : c.Contains("red") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone14,5") || combined.Contains("iphone 13"))
            return $"iphone/Standard/iphone-13-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "4" : c.Contains("pink") ? "6" : c.Contains("red") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone13,3") || combined.Contains("iphone13,4") || combined.Contains("12 pro"))
            return $"iphone/Pro/iphone-12-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : "1")}.png";
        if (combined.Contains("iphone13,1") || combined.Contains("12 mini"))
            return $"iphone/Mini/iphone-12-mini-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("green") ? "6" : c.Contains("blue") ? "9" : c.Contains("red") ? "11" : c.Contains("purple") ? "18" : "1")}.png";
        if (combined.Contains("iphone13,2") || combined.Contains("iphone 12"))
            return $"iphone/Standard/iphone-12-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("green") ? "6" : c.Contains("blue") ? "9" : c.Contains("red") ? "11" : c.Contains("purple") ? "18" : "1")}.png";
        if (combined.Contains("iphone12,3") || combined.Contains("iphone12,5") || combined.Contains("11 pro"))
            return $"iphone/Pro/iphone-11-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "4" : c.Contains("green") ? "12" : "1")}.png";
        if (combined.Contains("iphone12,1") || combined.Contains("iphone 11"))
            return $"iphone/Standard/iphone-11-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("yellow") ? "6" : c.Contains("green") ? "7" : c.Contains("purple") ? "11" : c.Contains("red") ? "12" : "1")}.png";
        if (combined.Contains("iphone11,8") || combined.Contains("xr"))
            return $"iphone/Standard/iphone-xr-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("yellow") ? "6" : c.Contains("blue") ? "7" : c.Contains("coral") || c.Contains("orange") ? "8" : c.Contains("red") ? "9" : "1")}.png";
        if (combined.Contains("iphone11,2") || combined.Contains("iphone11,4") || combined.Contains("iphone11,6") || combined.Contains("xs"))
            return $"iphone/Pro/iphone-xs-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "4" : "1")}.png";
        if (combined.Contains("iphone10,3") || combined.Contains("iphone10,6") || combined.Contains("iphone x"))
            return $"iphone/Pro/iphone-x-{(c.Contains("silver") || c.Contains("white") ? "2" : "1")}.png";
        if (combined.Contains("se"))
            return $"iphone/SE/iphone-se3-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("red") ? "6" : "1")}.png";
        return "iphone/Standard/iphone.png";
    }

    private static string ResolveIpadIconPath(AppleDeviceHardwareInfo hardware)
    {
        var combined = $"{hardware.ModelNumber} {hardware.Generation} {hardware.BoardName}".ToLowerInvariant();
        var c = hardware.Color.ToLowerInvariant();
        var isCellular = combined.Contains("cellular") || combined.Contains("wwan") || combined.Contains("3g");
        var conn = isCellular ? "wwan" : "wifi";

        if (combined.Contains("pro"))
        {
            if (combined.Contains("m5"))
                return combined.Contains("11-inch") || combined.Contains("11 inch")
                    ? $"ipad/Pro/ipad-pro-11-inch-m5-{(IsLightColor(c) ? "2" : "1")}.png"
                    : $"ipad/Pro/ipad-pro-13-inch-m5-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("m4"))
                return $"ipad/Pro/ipad-pro-m4-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("10.5"))
                return $"ipad/Pro/ipad-pro-10point5-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : c.Contains("rose") ? "4" : "1")}.png";
            if (combined.Contains("9.7"))
                return $"ipad/Pro/ipad-pro-9point7-{conn}-{(c.Contains("silver") ? "dadcdb" : c.Contains("gold") ? "e1ccb7" : c.Contains("rose") ? "e4c1b9" : "b9b7ba")}.png";
            if (HasModel(combined, "ipad6,7", "ipad6,8", "ipad7,1", "ipad7,2") ||
                (combined.Contains("12.9") && (combined.Contains("1st") || combined.Contains("2nd"))))
                return $"ipad/Pro/ipad-pro-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("11-inch") || combined.Contains("11 inch") ||
                HasModel(combined, "ipad8,1", "ipad8,2", "ipad8,3", "ipad8,4", "ipad8,9", "ipad8,10",
                    "ipad13,4", "ipad13,5", "ipad13,6", "ipad13,7", "ipad14,3", "ipad14,4"))
                return $"ipad/Pro/ipad-pro-11-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("12.9") ||
                HasModel(combined, "ipad8,5", "ipad8,6", "ipad8,7", "ipad8,8", "ipad8,11", "ipad8,12",
                    "ipad13,8", "ipad13,9", "ipad13,10", "ipad13,11", "ipad14,5", "ipad14,6"))
                return $"ipad/Pro/ipad-pro-12point9-{(IsLightColor(c) ? "2" : "1")}.png";

            return $"ipad/Pro/ipad-pro-m4-{(IsLightColor(c) ? "2" : "1")}.png";
        }

        if (combined.Contains("mini"))
        {
            if (combined.Contains("a17") || combined.Contains("ipad16,1") || combined.Contains("ipad16,2"))
                return $"ipad/Mini/ipad-mini-a17-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("6th") || combined.Contains("ipad14,1") || combined.Contains("ipad14,2"))
                return $"ipad/Mini/ipad-mini6-{(c.Contains("starlight") || c.Contains("silver") ? "3" : c.Contains("purple") ? "6" : c.Contains("pink") ? "7" : "1")}.png";
            if (combined.Contains("5th") || combined.Contains("ipad11,1") || combined.Contains("ipad11,2"))
                return $"ipad/Mini/ipad-mini5-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
            if (combined.Contains("mini 4") || combined.Contains("ipad5,1") || combined.Contains("ipad5,2"))
                return $"ipad/Mini/ipad-mini4-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("mini 3") || combined.Contains("ipad4,7") || combined.Contains("ipad4,8") || combined.Contains("ipad4,9"))
                return $"ipad/Mini/ipad-mini3-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("mini 2") || combined.Contains("ipad4,4") || combined.Contains("ipad4,5") || combined.Contains("ipad4,6"))
                return $"ipad/Mini/ipad-mini2-{(c.Contains("silver") ? "d7d9d8" : "99989b")}.png";
            if (combined.Contains("1st") || combined.Contains("ipad2,5") || combined.Contains("ipad2,6") || combined.Contains("ipad2,7"))
                return $"ipad/Mini/ipad-mini-{(IsLightColor(c) ? "white" : "black")}-{(isCellular ? "3g" : "wifi")}.png";
            return "ipad/Mini/ipad-mini6-1.png";
        }

        if (combined.Contains("air"))
        {
            if (combined.Contains("m4"))
                return combined.Contains("13-inch")
                    ? $"ipad/Air/ipad-air-13-inch-m4-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png"
                    : $"ipad/Air/ipad-air-11-inch-m4-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("m3"))
                return $"ipad/Air/ipad-air-m3-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("m2"))
                return $"ipad/Air/ipad-air-m2-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("5th") || combined.Contains("ipad13,16") || combined.Contains("ipad13,17"))
                return $"ipad/Air/ipad-air5-{(c.Contains("starlight") || c.Contains("silver") ? "3" : c.Contains("pink") ? "4" : c.Contains("purple") ? "6" : c.Contains("blue") ? "7" : "1")}.png";
            if (combined.Contains("4th") || combined.Contains("ipad13,1") || combined.Contains("ipad13,2"))
                return $"ipad/Air/ipad-air4-{(c.Contains("silver") ? "2" : c.Contains("rose") ? "3" : c.Contains("green") ? "4" : c.Contains("blue") ? "5" : "1")}.png";
            if (combined.Contains("3rd") || combined.Contains("ipad11,3") || combined.Contains("ipad11,4"))
                return $"ipad/Air/ipad-air3-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
            if (combined.Contains("air 2") || combined.Contains("ipad5,3") || combined.Contains("ipad5,4"))
                return $"ipad/Air/ipad-air2-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("1st") || combined.Contains("ipad4,1") || combined.Contains("ipad4,2") || combined.Contains("ipad4,3"))
                return $"ipad/Air/ipad-air-{(c.Contains("silver") ? "d7d9d8" : "99989b")}.png";
            return "ipad/Air/ipad-air5-1.png";
        }

        if (combined.Contains("a16") || combined.Contains("ipad15,7") || combined.Contains("ipad15,8"))
            return $"ipad/Standard/ipad-a16-{(c.Contains("blue") ? "2" : c.Contains("pink") ? "3" : c.Contains("yellow") ? "4" : "1")}.png";
        if (combined.Contains("10th") || combined.Contains("ipad13,18") || combined.Contains("ipad13,19"))
            return $"ipad/Standard/ipad-10-{(c.Contains("blue") ? "2" : c.Contains("pink") ? "3" : c.Contains("yellow") ? "4" : "1")}.png";
        if (combined.Contains("9th") || combined.Contains("ipad12,1") || combined.Contains("ipad12,2"))
            return $"ipad/Standard/ipad-9-{conn}-{(c.Contains("silver") ? "2" : "1")}.png";
        if (combined.Contains("8th") || combined.Contains("ipad11,6") || combined.Contains("ipad11,7"))
            return $"ipad/Standard/ipad-8-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("7th") || combined.Contains("ipad7,11") || combined.Contains("ipad7,12"))
            return $"ipad/Standard/ipad-7-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("6th") || combined.Contains("ipad7,5") || combined.Contains("ipad7,6"))
            return $"ipad/Standard/ipad-6-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("ipad 2") || combined.Contains("ipad2,1") || combined.Contains("ipad2,2") || combined.Contains("ipad2,3") || combined.Contains("ipad2,4"))
            return $"ipad/Standard/ipad-2-{(IsLightColor(c) ? "white" : "black")}.png";

        return "ipad/Standard/ipad.png";
    }

    private static bool IsLightColor(string colorLower) =>
        colorLower.Contains("silver") || colorLower.Contains("white") || colorLower.Contains("starlight");

    // Model identifiers are compared whole: "ipad8,11" is a different device from "ipad8,1".
    private static readonly char[] ModelSeparators = { ' ', '(', ')', ';', '\t' };

    private static bool HasModel(string combined, params string[] identifiers)
    {
        foreach (var token in combined.Split(ModelSeparators, StringSplitOptions.RemoveEmptyEntries))
            if (Array.IndexOf(identifiers, token) >= 0) return true;
        return false;
    }

    private static string ExtractGenerationNumber(string generation)
    {
        foreach (var ch in generation)
            if (char.IsDigit(ch)) return ch.ToString();
        return string.Empty;
    }

    private static string NormalizeIconColor(string color)
    {
        if (string.IsNullOrWhiteSpace(color)) return "Silver";
        if (color.Contains("Space", StringComparison.OrdinalIgnoreCase)) return "SpaceGray";
        if (color.Contains("Dark", StringComparison.OrdinalIgnoreCase) || color.Contains("Graphite", StringComparison.OrdinalIgnoreCase)) return "DarkGray";
        if (color.Contains("Black", StringComparison.OrdinalIgnoreCase)) return "Black";
        if (color.Contains("White", StringComparison.OrdinalIgnoreCase)) return "White";
        if (color.Contains("Blue", StringComparison.OrdinalIgnoreCase)) return "Blue";
        if (color.Contains("Green", StringComparison.OrdinalIgnoreCase)) return "Green";
        if (color.Contains("Pink", StringComparison.OrdinalIgnoreCase)) return "Pink";
        if (color.Contains("Purple", StringComparison.OrdinalIgnoreCase)) return "Purple";
        if (color.Contains("Red", StringComparison.OrdinalIgnoreCase)) return "Red";
        if (color.Contains("Orange", StringComparison.OrdinalIgnoreCase)) return "Orange";
        if (color.Contains("Yellow", StringComparison.OrdinalIgnoreCase)) return "Yellow";
        if (color.Contains("Gold", StringComparison.OrdinalIgnoreCase)) return "Gold";
        return "Silver";
    }
}
