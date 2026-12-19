using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Rise.App.Player;

internal sealed class StreamingSessionStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "streaming-sessions.json");

    private static readonly object SyncLock = new();

    internal static StreamingSession? Load(StreamingProvider provider)
    {
        lock (SyncLock)
        {
            var all = ReadAllUnsafe();
            return all.TryGetValue(provider.ToString(), out var session) && !session.IsExpired
                ? session
                : null;
        }
    }

    internal static void Save(StreamingSession session)
    {
        lock (SyncLock)
        {
            var all = ReadAllUnsafe();
            all[session.Provider.ToString()] = session;
            WriteAllUnsafe(all);
        }
    }

    internal static void Clear(StreamingProvider provider)
    {
        lock (SyncLock)
        {
            var all = ReadAllUnsafe();
            if (all.Remove(provider.ToString()))
                WriteAllUnsafe(all);
        }
    }

    private static Dictionary<string, StreamingSession> ReadAllUnsafe()
    {
        try
        {
            if (!File.Exists(StorePath)) return new Dictionary<string, StreamingSession>(StringComparer.Ordinal);
            var json = File.ReadAllText(StorePath);
            return JsonSerializer.Deserialize<Dictionary<string, StreamingSession>>(json)
                   ?? new Dictionary<string, StreamingSession>(StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return new Dictionary<string, StreamingSession>(StringComparer.Ordinal);
        }
    }

    private static void WriteAllUnsafe(Dictionary<string, StreamingSession> sessions)
    {
        try
        {
            var directory = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(sessions));
        }
        catch (Exception)
        {
            // Ignore persistence failures; session remains valid in memory.
        }
    }
}
