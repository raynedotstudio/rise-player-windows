using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;

namespace Rise.Extensions.Shared;

// Reads an extension's embedded Strings\en-US\Resources.resw. Missing keys return the key itself.
// Linked into each extension project; each extension passes its own assembly and resource name.
internal static class EmbeddedResw
{
    internal static Dictionary<string, string> Load(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Missing embedded resource '{resourceName}'.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    // The texts are always written the same way, so they are picked out as they are. .NET's XML library takes megabytes and a
    // moment to load, and nothing else in the player uses it.
    internal static Dictionary<string, string> Parse(ReadOnlySpan<char> xml)
    {
        var values = new Dictionary<string, string>();
        while (Next(ref xml, "<", ">", out var tag))
        {
            // A comment may hold examples, and may have a > in it.
            if (tag.StartsWith("!--"))
            {
                if (!tag.EndsWith("--") && !Next(ref xml, "", "-->", out _)) break;
                continue;
            }
            if (!tag.StartsWith("data ") || !Next(ref tag, "name=\"", "\"", out var name)) continue;
            if (!Next(ref xml, "", "</data>", out var data)) break;
            values.Add(Decode(name), Next(ref data, "<value>", "</value>", out var value) ? Decode(value) : "");
        }
        return values;
    }

    internal static string Lookup(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : key;

    // What is between two marks, and moves past the second.
    private static bool Next(ref ReadOnlySpan<char> text, string before, string after, out ReadOnlySpan<char> found)
    {
        found = default;
        var start = text.IndexOf(before);
        if (start < 0) return false;
        text = text[(start + before.Length)..];
        var end = text.IndexOf(after);
        if (end < 0) return false;
        found = text[..end];
        text = text[(end + after.Length)..];
        return true;
    }

    // As XML does, a line always ends in one character.
    private static string Decode(ReadOnlySpan<char> text) => WebUtility.HtmlDecode(text.ToString().ReplaceLineEndings("\n"));
}
