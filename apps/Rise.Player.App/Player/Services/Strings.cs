using System;
using System.Collections.Concurrent;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Rise.App.Player.Services;

internal static class Strings
{
    private static readonly ResourceLoader Loader = new();
    // Windows takes far longer to find a text than this does, and the language only changes with a restart.
    private static readonly ConcurrentDictionary<string, string> Known = new(StringComparer.Ordinal);

    public static string Get(string key) => Known.GetOrAdd(key, static key => Find(key));

    private static string Find(string key)
    {
        var resourceId = key.Replace('.', '/');
        var value = Loader.GetString(resourceId);
        return string.IsNullOrEmpty(value) ? resourceId : value;
    }

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);
}
