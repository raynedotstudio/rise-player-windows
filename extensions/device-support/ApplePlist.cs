using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace Rise.DeviceSupport;

// Reads Apple's XML property lists, whose dictionaries are a flat run of alternating key and value elements.
internal static class ApplePlist
{
    // Plists name a DTD on apple.com, which is never fetched.
    private static readonly XmlReaderSettings ReaderSettings = new() { DtdProcessing = DtdProcessing.Ignore };

    // The plist's root element, or null when the text is empty or is not well-formed.
    public static XElement? ParseRoot(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), ReaderSettings);
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            // A device can send a truncated plist, or an iPod hold a damaged one. Both mean the values are unknown.
            return null;
        }
    }

    // The string, integer and boolean values of the plist's top-level dictionary. Empty when there is none.
    public static Dictionary<string, string> ParseFlatDict(string? xml) =>
        ReadFlatDict(ParseRoot(xml)?.Element("dict"));

    public static Dictionary<string, string> ReadFlatDict(XElement? dict)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in Entries(dict))
        {
            if (value.Name.LocalName is "string" or "integer")
                result[key.Trim()] = value.Value.Trim();
            else if (value.Name.LocalName is "true" or "false")
                result[key.Trim()] = value.Name.LocalName;
        }
        return result;
    }

    public static IEnumerable<(string Key, XElement Value)> Entries(XElement? dict)
    {
        if (dict is null) yield break;
        string? key = null;
        foreach (var element in dict.Elements())
        {
            if (element.Name == "key") key = element.Value;
            else if (key is not null)
            {
                yield return (key, element);
                key = null;
            }
        }
    }
}
