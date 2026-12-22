using System;

namespace Rise.DeviceSupport;

// Works out a device's type, generation and colour from the identifiers it reports: model number, serial, USB ID, UDID.
public static partial class AppleDeviceParser
{
    public static string DetectDeviceType(string? name, string? model, string? sysInfoContent, string? usbPid = null)
    {
        var combined = $"{name} {model} {sysInfoContent}";
        if (combined.Contains("iphone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (combined.Contains("ipad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (combined.Contains("touch", StringComparison.OrdinalIgnoreCase)) return "iPod touch";
        if (combined.Contains("nano", StringComparison.OrdinalIgnoreCase)) return "iPod nano";
        if (combined.Contains("shuffle", StringComparison.OrdinalIgnoreCase)) return "iPod shuffle";
        if (combined.Contains("mini", StringComparison.OrdinalIgnoreCase)) return "iPod mini";
        if (combined.Contains("classic", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("video", StringComparison.OrdinalIgnoreCase)) return "iPod classic";

        var (pidType, _) = InferFromUsbPid(usbPid);
        return string.IsNullOrEmpty(pidType) ? "iPod" : pidType;
    }

    private static (string Type, string Generation, string Color) InferTypeGenerationAndColor(
        string modelNumber,
        string boardName,
        string? usbPid,
        string? serialNumber,
        string? usbUdid,
        string? name,
        string? model,
        string? sysInfoText)
    {
        var (serialType, serialGen, serialColor) = InferFromSerialSuffix(serialNumber);

        var m = modelNumber.ToUpperInvariant();
        if (m.StartsWith("MA444") || m.StartsWith("MA446") || m.StartsWith("MA448") || m.StartsWith("MA450"))
            return ("iPod", "5th generation (Video)", serialColor);
        if (m.StartsWith("MB029") || m.StartsWith("MB145") || m.StartsWith("MB147") || m.StartsWith("MB150") ||
            m.StartsWith("MB562") || m.StartsWith("MB565") || m.StartsWith("MC293") || m.StartsWith("MC297"))
            return ("iPod classic", m.StartsWith("MC") ? "6th/7th generation" : "6th generation", serialColor);
        if (m.StartsWith("MA004") || m.StartsWith("MA005") || m.StartsWith("MA099") || m.StartsWith("MA107"))
            return ("iPod nano", "1st generation", serialColor);
        if (m.StartsWith("MA477") || m.StartsWith("MA426") || m.StartsWith("MA428") || m.StartsWith("MA487") || m.StartsWith("MA489") || m.StartsWith("MA497"))
            return ("iPod nano", "2nd generation", serialColor);
        if (m.StartsWith("MA978") || m.StartsWith("MA980") || m.StartsWith("MB249") || m.StartsWith("MB253") || m.StartsWith("MB257") || m.StartsWith("MB261"))
            return ("iPod nano", "3rd generation", serialColor);
        if (m.StartsWith("MB598") || m.StartsWith("MB732") || m.StartsWith("MB735") || m.StartsWith("MB739") || m.StartsWith("MB754") || m.StartsWith("MB903") || m.StartsWith("MB905"))
            return ("iPod nano", "4th generation", serialColor);
        if (m.StartsWith("MC027") || m.StartsWith("MC031") || m.StartsWith("MC034") || m.StartsWith("MC037") || m.StartsWith("MC040") || m.StartsWith("MC043") || m.StartsWith("MC046") || m.StartsWith("MC049") || m.StartsWith("MC050"))
            return ("iPod nano", "5th generation", serialColor);
        if (m.StartsWith("MC525") || m.StartsWith("MC526") || m.StartsWith("MC688") || m.StartsWith("MC689") || m.StartsWith("MC690") || m.StartsWith("MC691") || m.StartsWith("MC692") || m.StartsWith("MC693") || m.StartsWith("MC694") || m.StartsWith("MC695"))
            return ("iPod nano", "6th generation", serialColor);
        if (m.StartsWith("MD475") || m.StartsWith("MD476") || m.StartsWith("MD477") || m.StartsWith("MD478") || m.StartsWith("MD479") || m.StartsWith("MD480") || m.StartsWith("MD481") || m.StartsWith("MKMV2") || m.StartsWith("MKMX2"))
            return ("iPod nano", "7th generation", serialColor);
        if (m.StartsWith("M9160") || m.StartsWith("M9434") || m.StartsWith("M9435") || m.StartsWith("M9436") || m.StartsWith("M9437") || m.StartsWith("M9800") || m.StartsWith("M9801") || m.StartsWith("M9802") || m.StartsWith("M9803") || m.StartsWith("M9804") || m.StartsWith("M9805") || m.StartsWith("M9806") || m.StartsWith("M9807"))
            return ("iPod mini", m.StartsWith("M98") ? "2nd generation" : "1st generation", serialColor);

        if (!string.IsNullOrEmpty(serialType))
            return (serialType, serialGen, serialColor);

        var detectedType = DetectDeviceType(name, $"{model} {boardName} {modelNumber}", sysInfoText, usbPid);
        var productGen = InferFromProductType(modelNumber);
        if (!string.IsNullOrEmpty(productGen))
            return (detectedType, productGen, serialColor);

        var (udidGen, udidColor) = InferFromUdid(serialNumber, detectedType);
        if (string.IsNullOrEmpty(udidGen))
            (udidGen, udidColor) = InferFromUdid(usbUdid, detectedType);
        if (!string.IsNullOrEmpty(udidGen))
            return (detectedType, udidGen, FirstNonEmpty(serialColor, udidColor));

        var (pidType, pidGen) = InferFromUsbPid(usbPid);
        if (!string.IsNullOrEmpty(pidType))
            return (pidType, pidGen, serialColor);

        var fallbackGen = !string.IsNullOrWhiteSpace(model) && !model.Equals("Apple iPod USB Device", StringComparison.OrdinalIgnoreCase) &&
                          !model.Equals("Apple iPhone", StringComparison.OrdinalIgnoreCase) && !model.Equals("Apple iPad", StringComparison.OrdinalIgnoreCase)
            ? model
            : string.Empty;

        return (detectedType, fallbackGen, serialColor);
    }

    private static (string Generation, string Color) InferFromUdid(string? serialOrUdid, string deviceType)
    {
        if (string.IsNullOrWhiteSpace(serialOrUdid)) return (string.Empty, string.Empty);
        var clean = serialOrUdid.Replace("-", string.Empty).Trim().ToUpperInvariant();
        if (clean.Length < 20) return (string.Empty, string.Empty);

        // Modern Apple Silicon UDIDs begin with an 8-hex-digit chip ID (e.g. 00008130 = A17 Pro).
        var chip = clean[..8];
        if (deviceType.Equals("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return chip switch
            {
                "00008160" => ("iPhone Duo", string.Empty),
                "00008150" => ("iPhone 16 Pro", string.Empty),
                "00008140" => ("iPhone 16", string.Empty),
                "00008130" => ("iPhone 15 Pro", string.Empty),
                "00008120" => ("iPhone 14 Pro / iPhone 15", string.Empty),
                "00008110" => ("iPhone 13 / iPhone 14", string.Empty),
                "00008101" => ("iPhone 12", string.Empty),
                "00008030" => ("iPhone 11", string.Empty),
                "00008020" => ("iPhone XS / XR", string.Empty),
                "00008015" => ("iPhone X / 8", string.Empty),
                "00008010" => ("iPhone 7", string.Empty),
                _ => (string.Empty, string.Empty),
            };
        }

        if (deviceType.Equals("iPad", StringComparison.OrdinalIgnoreCase))
        {
            return chip switch
            {
                "00008132" => ("iPad Pro (M4)", string.Empty),
                "00008112" => ("iPad Air / Pro (M2)", string.Empty),
                "00008103" => ("iPad Air / Pro (M1)", string.Empty),
                "00008101" => ("iPad Air (4th generation)", string.Empty),
                "00008027" => ("iPad Pro (3rd/4th generation)", string.Empty),
                _ => (string.Empty, string.Empty),
            };
        }

        if (deviceType.Equals("iPod touch", StringComparison.OrdinalIgnoreCase) && chip == "00008010")
            return ("7th generation", string.Empty);

        return (string.Empty, string.Empty);
    }

    private static string InferFromProductType(string modelNumber)
    {
        return modelNumber.Trim().ToLowerInvariant() switch
        {
            // iPhone
            "iphone19,4" => "iPhone Duo",
            "iphone18,1" => "iPhone 17 Pro",
            "iphone18,2" => "iPhone 17 Pro Max",
            "iphone18,3" => "iPhone 17",
            "iphone18,4" => "iPhone Air",
            "iphone18,5" => "iPhone 17e",
            "iphone17,1" => "iPhone 16 Pro",
            "iphone17,2" => "iPhone 16 Pro Max",
            "iphone17,3" => "iPhone 16",
            "iphone17,4" => "iPhone 16 Plus",
            "iphone17,5" => "iPhone 16e",
            "iphone16,1" => "iPhone 15 Pro",
            "iphone16,2" => "iPhone 15 Pro Max",
            "iphone15,4" => "iPhone 15",
            "iphone15,5" => "iPhone 15 Plus",
            "iphone15,2" => "iPhone 14 Pro",
            "iphone15,3" => "iPhone 14 Pro Max",
            "iphone14,7" => "iPhone 14",
            "iphone14,8" => "iPhone 14 Plus",
            "iphone14,6" => "iPhone SE (3rd generation)",
            "iphone14,2" => "iPhone 13 Pro",
            "iphone14,3" => "iPhone 13 Pro Max",
            "iphone14,4" => "iPhone 13 mini",
            "iphone14,5" => "iPhone 13",
            "iphone13,3" => "iPhone 12 Pro",
            "iphone13,4" => "iPhone 12 Pro Max",
            "iphone13,1" => "iPhone 12 mini",
            "iphone13,2" => "iPhone 12",
            "iphone12,8" => "iPhone SE (2nd generation)",
            "iphone12,3" => "iPhone 11 Pro",
            "iphone12,5" => "iPhone 11 Pro Max",
            "iphone12,1" => "iPhone 11",
            "iphone11,8" => "iPhone XR",
            "iphone11,2" => "iPhone XS",
            "iphone11,4" or "iphone11,6" => "iPhone XS Max",
            "iphone10,3" or "iphone10,6" => "iPhone X",
            "iphone10,1" or "iphone10,4" => "iPhone 8",
            "iphone10,2" or "iphone10,5" => "iPhone 8 Plus",
            "iphone9,1" or "iphone9,3" => "iPhone 7",
            "iphone9,2" or "iphone9,4" => "iPhone 7 Plus",
            "iphone8,4" => "iPhone SE (1st generation)",
            "iphone8,1" => "iPhone 6s",
            "iphone8,2" => "iPhone 6s Plus",
            "iphone7,2" => "iPhone 6",
            "iphone7,1" => "iPhone 6 Plus",

            // iPad (Standard)
            "ipad1,1" => "iPad (1st generation) (Wi-Fi)",
            "ipad1,2" => "iPad (1st generation) (Wi-Fi + Cellular)",
            "ipad2,1" or "ipad2,4" => "iPad 2 (Wi-Fi)",
            "ipad2,2" or "ipad2,3" => "iPad 2 (Wi-Fi + Cellular)",
            "ipad3,1" => "iPad (3rd generation) (Wi-Fi)",
            "ipad3,2" or "ipad3,3" => "iPad (3rd generation) (Wi-Fi + Cellular)",
            "ipad3,4" => "iPad (4th generation) (Wi-Fi)",
            "ipad3,5" or "ipad3,6" => "iPad (4th generation) (Wi-Fi + Cellular)",
            "ipad6,11" => "iPad (5th generation) (Wi-Fi)",
            "ipad6,12" => "iPad (5th generation) (Wi-Fi + Cellular)",
            "ipad7,5" => "iPad (6th generation) (Wi-Fi)",
            "ipad7,6" => "iPad (6th generation) (Wi-Fi + Cellular)",
            "ipad7,11" => "iPad (7th generation) (Wi-Fi)",
            "ipad7,12" => "iPad (7th generation) (Wi-Fi + Cellular)",
            "ipad11,6" => "iPad (8th generation) (Wi-Fi)",
            "ipad11,7" => "iPad (8th generation) (Wi-Fi + Cellular)",
            "ipad12,1" => "iPad (9th generation) (Wi-Fi)",
            "ipad12,2" => "iPad (9th generation) (Wi-Fi + Cellular)",
            "ipad13,18" => "iPad (10th generation) (Wi-Fi)",
            "ipad13,19" => "iPad (10th generation) (Wi-Fi + Cellular)",
            "ipad15,7" => "iPad (A16) (Wi-Fi)",
            "ipad15,8" => "iPad (A16) (Wi-Fi + Cellular)",

            // iPad mini
            "ipad2,5" => "iPad mini (1st generation) (Wi-Fi)",
            "ipad2,6" or "ipad2,7" => "iPad mini (1st generation) (Wi-Fi + Cellular)",
            "ipad4,4" => "iPad mini 2 (Wi-Fi)",
            "ipad4,5" or "ipad4,6" => "iPad mini 2 (Wi-Fi + Cellular)",
            "ipad4,7" => "iPad mini 3 (Wi-Fi)",
            "ipad4,8" or "ipad4,9" => "iPad mini 3 (Wi-Fi + Cellular)",
            "ipad5,1" => "iPad mini 4 (Wi-Fi)",
            "ipad5,2" => "iPad mini 4 (Wi-Fi + Cellular)",
            "ipad11,1" => "iPad mini (5th generation) (Wi-Fi)",
            "ipad11,2" => "iPad mini (5th generation) (Wi-Fi + Cellular)",
            "ipad14,1" => "iPad mini (6th generation) (Wi-Fi)",
            "ipad14,2" => "iPad mini (6th generation) (Wi-Fi + Cellular)",
            "ipad16,1" => "iPad mini (A17 Pro) (Wi-Fi)",
            "ipad16,2" => "iPad mini (A17 Pro) (Wi-Fi + Cellular)",

            // iPad Air
            "ipad4,1" => "iPad Air (1st generation) (Wi-Fi)",
            "ipad4,2" or "ipad4,3" => "iPad Air (1st generation) (Wi-Fi + Cellular)",
            "ipad5,3" => "iPad Air 2 (Wi-Fi)",
            "ipad5,4" => "iPad Air 2 (Wi-Fi + Cellular)",
            "ipad11,3" => "iPad Air (3rd generation) (Wi-Fi)",
            "ipad11,4" => "iPad Air (3rd generation) (Wi-Fi + Cellular)",
            "ipad13,1" => "iPad Air (4th generation) (Wi-Fi)",
            "ipad13,2" => "iPad Air (4th generation) (Wi-Fi + Cellular)",
            "ipad13,16" => "iPad Air (5th generation) (Wi-Fi)",
            "ipad13,17" => "iPad Air (5th generation) (Wi-Fi + Cellular)",
            "ipad14,8" => "iPad Air 11-inch (M2) (Wi-Fi)",
            "ipad14,9" => "iPad Air 11-inch (M2) (Wi-Fi + Cellular)",
            "ipad14,10" => "iPad Air 13-inch (M2) (Wi-Fi)",
            "ipad14,11" => "iPad Air 13-inch (M2) (Wi-Fi + Cellular)",
            "ipad15,3" => "iPad Air 11-inch (M3) (Wi-Fi)",
            "ipad15,4" => "iPad Air 11-inch (M3) (Wi-Fi + Cellular)",
            "ipad15,5" => "iPad Air 13-inch (M3) (Wi-Fi)",
            "ipad15,6" => "iPad Air 13-inch (M3) (Wi-Fi + Cellular)",
            "ipad16,8" => "iPad Air 11-inch (M4) (Wi-Fi)",
            "ipad16,9" => "iPad Air 11-inch (M4) (Wi-Fi + Cellular)",
            "ipad16,10" => "iPad Air 13-inch (M4) (Wi-Fi)",
            "ipad16,11" => "iPad Air 13-inch (M4) (Wi-Fi + Cellular)",

            // iPad Pro
            "ipad6,7" => "iPad Pro 12.9-inch (1st generation) (Wi-Fi)",
            "ipad6,8" => "iPad Pro 12.9-inch (1st generation) (Wi-Fi + Cellular)",
            "ipad6,3" => "iPad Pro 9.7-inch (Wi-Fi)",
            "ipad6,4" => "iPad Pro 9.7-inch (Wi-Fi + Cellular)",
            "ipad7,1" => "iPad Pro 12.9-inch (2nd generation) (Wi-Fi)",
            "ipad7,2" => "iPad Pro 12.9-inch (2nd generation) (Wi-Fi + Cellular)",
            "ipad7,3" => "iPad Pro 10.5-inch (Wi-Fi)",
            "ipad7,4" => "iPad Pro 10.5-inch (Wi-Fi + Cellular)",
            "ipad8,1" or "ipad8,2" => "iPad Pro 11-inch (1st generation) (Wi-Fi)",
            "ipad8,3" or "ipad8,4" => "iPad Pro 11-inch (1st generation) (Wi-Fi + Cellular)",
            "ipad8,5" or "ipad8,6" => "iPad Pro 12.9-inch (3rd generation) (Wi-Fi)",
            "ipad8,7" or "ipad8,8" => "iPad Pro 12.9-inch (3rd generation) (Wi-Fi + Cellular)",
            "ipad8,9" => "iPad Pro 11-inch (2nd generation) (Wi-Fi)",
            "ipad8,10" => "iPad Pro 11-inch (2nd generation) (Wi-Fi + Cellular)",
            "ipad8,11" => "iPad Pro 12.9-inch (4th generation) (Wi-Fi)",
            "ipad8,12" => "iPad Pro 12.9-inch (4th generation) (Wi-Fi + Cellular)",
            "ipad13,4" or "ipad13,5" => "iPad Pro 11-inch (3rd generation) (Wi-Fi)",
            "ipad13,6" or "ipad13,7" => "iPad Pro 11-inch (3rd generation) (Wi-Fi + Cellular)",
            "ipad13,8" or "ipad13,9" => "iPad Pro 12.9-inch (5th generation) (Wi-Fi)",
            "ipad13,10" or "ipad13,11" => "iPad Pro 12.9-inch (5th generation) (Wi-Fi + Cellular)",
            "ipad14,3" => "iPad Pro 11-inch (4th generation) (Wi-Fi)",
            "ipad14,4" => "iPad Pro 11-inch (4th generation) (Wi-Fi + Cellular)",
            "ipad14,5" => "iPad Pro 12.9-inch (6th generation) (Wi-Fi)",
            "ipad14,6" => "iPad Pro 12.9-inch (6th generation) (Wi-Fi + Cellular)",
            "ipad16,3" => "iPad Pro 11-inch (M4) (Wi-Fi)",
            "ipad16,4" => "iPad Pro 11-inch (M4) (Wi-Fi + Cellular)",
            "ipad16,5" => "iPad Pro 13-inch (M4) (Wi-Fi)",
            "ipad16,6" => "iPad Pro 13-inch (M4) (Wi-Fi + Cellular)",
            "ipad17,1" => "iPad Pro 11-inch (M5) (Wi-Fi)",
            "ipad17,2" => "iPad Pro 11-inch (M5) (Wi-Fi + Cellular)",
            "ipad17,3" => "iPad Pro 13-inch (M5) (Wi-Fi)",
            "ipad17,4" => "iPad Pro 13-inch (M5) (Wi-Fi + Cellular)",

            // iPod touch
            "ipod9,1" => "7th generation",
            "ipod7,1" => "6th generation",
            "ipod5,1" => "5th generation",
            _ => string.Empty,
        };
    }

    private static string MapLockdownColor(string? rawColor, string modelNumber)
    {
        if (string.IsNullOrWhiteSpace(rawColor)) return string.Empty;
        var c = rawColor.Trim();
        var m = modelNumber.Trim().ToLowerInvariant();

        if (c.StartsWith('#'))
        {
            return c.ToLowerInvariant() switch
            {
                "#3b3b3c" or "#1c1c1e" or "#252627" or "#2b2b2b" or "#000000" => "Black",
                "#f5f4f7" or "#ffffff" or "#f5f5f5" => "White",
                "#d7d9d8" or "#dadcdb" or "#dcdede" or "#e3e4e5" => "Silver",
                "#b4b5b9" or "#99989b" or "#b9b7ba" or "#aeb1b8" or "#6b6a6d" => "Space Gray",
                "#e1ccb5" or "#e1ccb7" or "#d4c5b3" or "#e5bdb5" => "Gold",
                "#e4c1b9" or "#e6c7c2" => "Rose Gold",
                _ => c,
            };
        }

        if (m == "iphone19,4")
        {
            return c switch
            {
                "1" or "2" => "Silver",
                "9" => "Space Black",
                _ => c,
            };
        }

        if (m is "iphone16,1" or "iphone16,2")
        {
            return c switch
            {
                "1" => "Black Titanium",
                "2" => "White Titanium",
                "5" => "Blue Titanium",
                "9" => "Natural Titanium",
                _ => c,
            };
        }

        if (m is "iphone17,1" or "iphone17,2")
        {
            return c switch
            {
                "1" => "Black Titanium",
                "2" => "White Titanium",
                "4" => "Natural Titanium",
                "5" => "Desert Titanium",
                _ => c,
            };
        }

        if (m is "ipad16,3" or "ipad16,4" or "ipad16,5" or "ipad16,6" or "ipad17,1" or "ipad17,2" or "ipad17,3" or "ipad17,4")
        {
            return c switch
            {
                "1" => "Space Black",
                "2" => "Silver",
                _ => c,
            };
        }

        if (m is "ipad13,18" or "ipad13,19" or "ipad15,7" or "ipad15,8")
        {
            return c switch
            {
                "1" => "Silver",
                "2" => "Blue",
                "3" => "Pink",
                "4" => "Yellow",
                _ => c,
            };
        }

        if (m is "ipad13,1" or "ipad13,2")
        {
            return c switch
            {
                "1" => "Space Gray",
                "2" => "Silver",
                "3" => "Rose Gold",
                "4" => "Green",
                "5" => "Sky Blue",
                _ => c,
            };
        }

        if (m.StartsWith("ipad", StringComparison.Ordinal))
        {
            return c switch
            {
                "1" => "Space Gray",
                "2" => "Silver",
                "3" => "Gold",
                "4" => "Rose Gold",
                "6" => "Purple",
                "7" => "Blue",
                _ => c,
            };
        }

        return c switch
        {
            "1" => "Black",
            "2" => "Silver",
            "3" => "Gold",
            "4" => "Space Gray",
            "5" => "Blue",
            "6" => "Green",
            "7" => "Pink",
            "8" => "Purple",
            "9" => "Red",
            "10" => "Yellow",
            _ => c,
        };
    }

    private static (string Type, string Generation) InferFromUsbPid(string? usbPid)
    {
        if (string.IsNullOrWhiteSpace(usbPid)) return (string.Empty, string.Empty);
        return usbPid.Trim().ToUpperInvariant() switch
        {
            "1203" => ("iPod", "4th generation"),
            "1204" => ("iPod photo", "4th generation"),
            "1205" => ("iPod mini", string.Empty),
            "1209" => ("iPod", "5th generation (Video)"),
            "120A" => ("iPod nano", "1st generation"),
            "1260" => ("iPod nano", "2nd generation"),
            "1261" => ("iPod classic", string.Empty),
            "1262" => ("iPod nano", "3rd generation"),
            "1263" => ("iPod nano", "4th generation"),
            "1265" => ("iPod nano", "5th generation"),
            "1266" => ("iPod nano", "6th generation"),
            "1267" => ("iPod nano", "7th generation"),
            "1291" or "1293" or "1299" or "129E" or "12AA" => ("iPod touch", string.Empty),
            "1300" or "1301" or "1302" or "1303" => ("iPod shuffle", string.Empty),
            "1290" or "1292" or "1294" or "1297" or "129C" or "12A0" or "12A8" => ("iPhone", string.Empty),
            "129A" or "129F" or "12A2" or "12A3" or "12A4" or "12A5" or "12A6" or "12AB" => ("iPad", string.Empty),
            _ => (string.Empty, string.Empty),
        };
    }

    private static (string Type, string Generation, string Color) InferFromSerialSuffix(string? serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
            return (string.Empty, string.Empty, string.Empty);

        var clean = serialNumber.Trim().ToUpperInvariant();
        if (clean.Length == 12)
        {
            var s4 = clean[^4..];
            var match4 = s4 switch
            {
                // iPhone 11 / 12 / 13
                "N735" => ("iPhone", "iPhone 11", "Black"),
                "N736" => ("iPhone", "iPhone 11", "White"),
                "N737" => ("iPhone", "iPhone 11", "Green"),
                "N738" => ("iPhone", "iPhone 11", "Yellow"),
                "N739" => ("iPhone", "iPhone 11", "Purple"),
                "N73A" => ("iPhone", "iPhone 11", "Red"),
                "GRX7" => ("iPhone", "iPhone 11 Pro", "Space Gray"),
                "0D87" => ("iPhone", "iPhone 12", "Black"),
                "0D88" => ("iPhone", "iPhone 12", "White"),
                "0F0N" => ("iPhone", "iPhone 13", "Midnight"),
                // iPod touch 5G / 6G / 7G
                "F4JW" => ("iPod touch", "5th generation", "Silver"),
                "F4JX" => ("iPod touch", "5th generation", "Black"),
                "F4JY" => ("iPod touch", "5th generation", "Blue"),
                "F4K1" => ("iPod touch", "5th generation", "Red"),
                "G996" => ("iPod touch", "6th generation", "Space Gray"),
                "G997" => ("iPod touch", "6th generation", "Silver"),
                "L7G1" => ("iPod touch", "7th generation", "Space Gray"),
                "L7G3" => ("iPod touch", "7th generation", "Silver"),
                _ => (string.Empty, string.Empty, string.Empty),
            };
            if (!string.IsNullOrEmpty(match4.Item1)) return match4;
        }

        if (clean.Length < 3)
            return (string.Empty, string.Empty, string.Empty);

        var suffix = clean[^3..];
        return suffix switch
        {
            "YMV" => ("iPod classic", "6th generation (80 GB)", "Silver"),
            "YMX" => ("iPod classic", "6th generation (80 GB)", "Black"),
            "Y5N" => ("iPod classic", "6th generation (160 GB)", "Silver"),
            "YMU" => ("iPod classic", "6th generation (160 GB)", "Black"),
            "2C5" => ("iPod classic", "6th generation (120 GB)", "Silver"),
            "2C7" => ("iPod classic", "6th generation (120 GB)", "Black"),
            "9ZS" => ("iPod classic", "7th generation (160 GB)", "Silver"),
            "9ZU" => ("iPod classic", "7th generation (160 GB)", "Black"),
            "TXK" or "SZ9" => ("iPod", "5th generation (Video)", "White"),
            "TXL" or "SZB" => ("iPod", "5th generation (Video)", "Black"),
            "Y0P" => ("iPod nano", "3rd generation (4 GB)", "Silver"),
            "Y0R" => ("iPod nano", "3rd generation (8 GB)", "Silver"),
            "YXR" => ("iPod nano", "3rd generation (8 GB)", "Black"),
            "YXV" => ("iPod nano", "3rd generation (8 GB)", "Blue"),
            "YXX" => ("iPod nano", "3rd generation (8 GB)", "Green"),
            "YXW" => ("iPod nano", "3rd generation (8 GB)", "Red"),
            "3QS" => ("iPod nano", "4th generation (8 GB)", "Silver"),
            "3QT" => ("iPod nano", "4th generation (8 GB)", "Black"),
            "3QU" => ("iPod nano", "4th generation (8 GB)", "Purple"),
            "3R0" => ("iPod nano", "4th generation (8 GB)", "Blue"),
            "5B7" => ("iPod nano", "4th generation (16 GB)", "Silver"),
            "5B8" => ("iPod nano", "4th generation (16 GB)", "Black"),
            "5B9" => ("iPod nano", "4th generation (16 GB)", "Blue"),
            "71V" => ("iPod nano", "5th generation (8 GB)", "Silver"),
            "71Y" => ("iPod nano", "5th generation (8 GB)", "Black"),
            "721" => ("iPod nano", "5th generation (8 GB)", "Blue"),
            "726" => ("iPod nano", "5th generation (16 GB)", "Silver"),
            "CMN" => ("iPod nano", "6th generation (8 GB)", "Silver"),
            "DNM" => ("iPod nano", "6th generation (16 GB)", "Silver"),
            "DNP" => ("iPod nano", "6th generation (16 GB)", "Graphite"),
            "F0N" => ("iPod nano", "7th generation (16 GB)", "Slate"),
            "F0P" => ("iPod nano", "7th generation (16 GB)", "Silver"),
            "F0Q" => ("iPod nano", "7th generation (16 GB)", "Purple"),
            _ => (string.Empty, string.Empty, string.Empty),
        };
    }

    private static string InferColorFromModel(string modelNumber)
    {
        var m = modelNumber.ToUpperInvariant();
        if (m.StartsWith("MA444") || m.StartsWith("MA004") || m.StartsWith("MB029") || m.StartsWith("MB145") || m.StartsWith("MB562") || m.StartsWith("MC293"))
            return "Silver";
        if (m.StartsWith("MA446") || m.StartsWith("MA099") || m.StartsWith("MB147") || m.StartsWith("MB150") || m.StartsWith("MB565") || m.StartsWith("MC297"))
            return "Black";
        if (m.StartsWith("MC525") || m.StartsWith("MB598") || m.StartsWith("MA978"))
            return "Silver";
        if (m.StartsWith("MC688")) return "Graphite";
        if (m.StartsWith("MC689")) return "Blue";
        if (m.StartsWith("MC690")) return "Green";
        if (m.StartsWith("MC691")) return "Orange";
        if (m.StartsWith("MC692")) return "Pink";
        if (m.StartsWith("MC693")) return "Red";
        return string.Empty;
    }
}
