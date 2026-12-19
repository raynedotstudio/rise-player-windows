using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Windows.UI.Text;

namespace Rise.Lyrics;

// Enumerates installed system font families and their actual available weights via DirectWrite.
internal static class SystemFonts
{
    internal sealed record WeightOption(string Name, ushort Weight);

    private static readonly (ushort Weight, string Name)[] WeightTable =
    {
        (100, "Thin"),
        (200, "ExtraLight"),
        (300, "Light"),
        (350, "SemiLight"),
        (400, "Normal"),
        (500, "Medium"),
        (600, "SemiBold"),
        (700, "Bold"),
        (800, "ExtraBold"),
        (900, "Black"),
        (950, "ExtraBlack"),
    };

    private static IReadOnlyList<string>? cachedFamilies;

    internal static IReadOnlyList<string> GetFamilies()
    {
        if (cachedFamilies != null) return cachedFamilies;

        var families = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            var factory = CreateFactory();
            if (factory != null)
            {
                factory.GetSystemFontCollection(out var collection, checkForUpdates: false);
                var count = collection.GetFontFamilyCount();
                var locale = CultureInfo.CurrentUICulture.Name;
                for (uint i = 0; i < count; i++)
                {
                    collection.GetFontFamily(i, out var family);
                    family.GetFamilyNames(out var names);
                    var name = ReadLocalizedName(names, locale);
                    if (!string.IsNullOrWhiteSpace(name)) families.Add(name);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DirectWrite font enumeration failed: {ex.Message}");
        }

        if (families.Count == 0)
        {
            foreach (var fallback in new[] { "Segoe UI", "Segoe UI Variable", "Arial", "Calibri", "Georgia", "Consolas" })
                families.Add(fallback);
        }

        cachedFamilies = new List<string>(families);
        return cachedFamilies;
    }

    internal static IReadOnlyList<WeightOption> GetWeights(string familyName)
    {
        var weights = new SortedSet<ushort>();
        var target = string.IsNullOrWhiteSpace(familyName) ? "Segoe UI Variable" : familyName;

        try
        {
            var factory = CreateFactory();
            if (factory != null)
            {
                factory.GetSystemFontCollection(out var collection, checkForUpdates: false);
                collection.FindFamilyName(target, out var index, out var exists);
                if (!exists && string.IsNullOrWhiteSpace(familyName))
                    collection.FindFamilyName("Segoe UI", out index, out exists);

                if (exists)
                {
                    collection.GetFontFamily(index, out var family);
                    var count = family.GetFontCount();
                    for (uint i = 0; i < count; i++)
                    {
                        family.GetFont(i, out var font);
                        var w = font.GetWeight();
                        if (w is >= 100 and <= 999) weights.Add((ushort)w);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DirectWrite weight lookup failed: {ex.Message}");
        }

        if (weights.Count == 0)
        {
            weights.Add(400);
            weights.Add(700);
        }

        var result = new List<WeightOption>(weights.Count);
        foreach (var w in weights)
            result.Add(new WeightOption(ToWeightName(w), w));
        return result;
    }

    internal static string ToWeightName(ushort weight)
    {
        foreach (var (value, name) in WeightTable)
        {
            if (value == weight) return name;
        }
        return weight.ToString(CultureInfo.InvariantCulture);
    }

    internal static FontWeight ParseFontWeight(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return new FontWeight(700);
        foreach (var (weight, name) in WeightTable)
        {
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
                return new FontWeight(weight);
        }
        return ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) && numeric is >= 100 and <= 999
            ? new FontWeight(numeric)
            : new FontWeight(400);
    }

    internal static bool IsKnownWeight(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var (_, name) in WeightTable)
        {
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) && numeric is >= 100 and <= 999;
    }

    private static string? ReadLocalizedName(IDWriteLocalizedStrings names, string locale)
    {
        if (!names.FindLocaleName(locale, out var index, out var exists) || !exists)
        {
            if (!names.FindLocaleName("en-us", out index, out exists) || !exists)
                index = 0;
        }
        if (names.GetCount() == 0) return null;
        names.GetStringLength(index, out var length);
        var buffer = new StringBuilder((int)length + 1);
        names.GetString(index, buffer, (uint)buffer.Capacity);
        return buffer.ToString();
    }

    private static IDWriteFactory? CreateFactory()
    {
        var iid = typeof(IDWriteFactory).GUID;
        return DWriteCreateFactory(0, ref iid, out var factory) == 0 ? factory as IDWriteFactory : null;
    }

    [DllImport("dwrite.dll", PreserveSig = true)]
    private static extern int DWriteCreateFactory(int factoryType, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

    [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFactory
    {
        void GetSystemFontCollection(out IDWriteFontCollection fontCollection, [MarshalAs(UnmanagedType.Bool)] bool checkForUpdates);
    }

    [ComImport, Guid("a84cee02-3eea-4eee-a827-87c1a02a0fcc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontCollection
    {
        [PreserveSig] uint GetFontFamilyCount();
        void GetFontFamily(uint index, out IDWriteFontFamily fontFamily);
        void FindFamilyName([MarshalAs(UnmanagedType.LPWStr)] string familyName, out uint index, [MarshalAs(UnmanagedType.Bool)] out bool exists);
    }

    [ComImport, Guid("da20d8ef-812a-4c43-9802-62ec4abd7add"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFontFamily
    {
        void GetFontCollection(out IDWriteFontCollection fontCollection);
        [PreserveSig] uint GetFontCount();
        void GetFont(uint index, out IDWriteFont font);
        void GetFamilyNames(out IDWriteLocalizedStrings names);
    }

    [ComImport, Guid("acd16696-8c14-4f5d-877e-fe3fc1d32737"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFont
    {
        void GetFontFamily(out IDWriteFontFamily fontFamily);
        [PreserveSig] int GetWeight();
    }

    [ComImport, Guid("08256209-099a-4b34-b86d-c22b110e7771"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteLocalizedStrings
    {
        [PreserveSig] uint GetCount();
        [return: MarshalAs(UnmanagedType.Bool)]
        [PreserveSig] bool FindLocaleName([MarshalAs(UnmanagedType.LPWStr)] string localeName, out uint index, [MarshalAs(UnmanagedType.Bool)] out bool exists);
        void GetLocaleNameLength(uint index, out uint length);
        void GetLocaleName(uint index, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder localeName, uint size);
        void GetStringLength(uint index, out uint length);
        void GetString(uint index, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder stringBuffer, uint size);
    }
}
