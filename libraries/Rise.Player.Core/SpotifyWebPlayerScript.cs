using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>
/// Reads Spotify's web player scripts for the hashes that name its queries, which change when Spotify updates a query.
/// The main script defines most of them; the rest are in smaller scripts loaded with the page that uses them. No I/O.
/// </summary>
public static partial class SpotifyWebPlayerScript
{
    private const string ScriptFolder = "https://open.spotifycdn.com/cdn/build/web-player/";

    /// <summary>The address of the main script in the web player's page; null when the page names none.</summary>
    public static string? FindMainScript(string html) =>
        MainScript().Match(html) is { Success: true } match ? match.Value : null;

    /// <summary>
    /// The addresses of the named page scripts (<c>xpui-routes-artist</c>, say). The main script lists every page
    /// script's name, then every one's version, each by the script's number. One it does not list is left out.
    /// </summary>
    public static IReadOnlyList<string> FindPageScripts(string mainScript, params string[] names)
    {
        const string between = "+\".\"+", end = "+\".js\"";
        foreach (Match start in PageScriptList().Matches(mainScript))
        {
            var stop = mainScript.IndexOf(end, start.Index, StringComparison.Ordinal);
            var middle = mainScript.IndexOf(between, start.Index, StringComparison.Ordinal);
            if (stop < 0 || middle < 0 || middle > stop) continue;

            var nameByNumber = ReadMap(mainScript[start.Index..middle]);
            var versionByNumber = ReadMap(mainScript[middle..stop]);
            return nameByNumber
                .Where(script => names.Contains(script.Value, StringComparer.Ordinal) && versionByNumber.ContainsKey(script.Key))
                .Select(script => $"{ScriptFolder}{script.Value}.{versionByNumber[script.Key]}.js")
                .ToArray();
        }
        return [];
    }

    /// <summary>The hash of each query a script defines, by the query's name.</summary>
    public static IReadOnlyDictionary<string, string> ReadQueryHashes(string script)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match query in QueryDefinition().Matches(script)) hashes[query.Groups[1].Value] = query.Groups[2].Value;
        return hashes;
    }

    private static Dictionary<string, string> ReadMap(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match pair in NumberedText().Matches(text)) map[pair.Groups[1].Value] = pair.Groups[2].Value;
        return map;
    }

    [GeneratedRegex(@"https://open\.spotifycdn\.com/cdn/build/web-player/web-player\.[^""'\s]+\.js")]
    private static partial Regex MainScript();

    [GeneratedRegex(@"\w\.u=\w+=>")]
    private static partial Regex PageScriptList();

    [GeneratedRegex(@"(\d+):""([\w.-]+)""")]
    private static partial Regex NumberedText();

    [GeneratedRegex(@"""(\w+)"",""(?:query|mutation)"",""([0-9a-f]{64})""")]
    private static partial Regex QueryDefinition();
}
