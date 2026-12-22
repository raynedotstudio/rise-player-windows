using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed class StreamingSessionStore
{
    private static readonly string StoreFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer");

    // Sign-in tokens are encrypted for the current Windows user (see UserDataProtection).
    private static readonly string StorePath = Path.Combine(StoreFolder, "streaming-sessions.bin");

    // Earlier builds wrote the tokens as plain JSON. Read once, re-saved encrypted, then deleted.
    private static readonly string LegacyPlainPath = Path.Combine(StoreFolder, "streaming-sessions.json");

    private static readonly object SyncLock = new();

    // The sessions last read, and the file they came from. The settings window can be another process, so a changed
    // file is read again.
    private static (DateTime WrittenAtUtc, Dictionary<string, StreamingSession> Sessions)? lastRead;

    internal static event EventHandler<StreamingProvider>? SessionChanged;

    internal static bool IsSignedIn(StreamingProvider provider) => Load(provider) is not null;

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
        SessionChanged?.Invoke(null, session.Provider);
    }

    /// <summary>
    /// The one streaming service the user is signed in to, or null. Rise uses one service at a time, so signing in
    /// to another first needs a sign-out.
    /// </summary>
    internal static StreamingProvider? SignedInProvider
    {
        get
        {
            lock (SyncLock)
            {
                var all = ReadAllUnsafe();
                foreach (var provider in Enum.GetValues<StreamingProvider>())
                    if (all.ContainsKey(provider.ToString())) return provider;
                return null;
            }
        }
    }

    /// <summary>
    /// Keeps one streaming service signed in. Earlier versions allowed both at once; Apple Music is kept, as the
    /// service listed first.
    /// </summary>
    internal static void EnforceSingleProvider()
    {
        if (SignedInProvider is not { } kept) return;
        foreach (var provider in Enum.GetValues<StreamingProvider>())
        {
            if (provider == kept || !HasSignedIn(provider)) continue;
            AppLog.Append("streaming.log", $"Signed out of {provider}: only one streaming service can be signed in at a time.");
            Clear(provider);
        }
    }

    /// <summary>True when the user signed in, even if the saved token has since expired and needs refreshing.</summary>
    internal static bool HasSignedIn(StreamingProvider provider)
    {
        lock (SyncLock)
            return ReadAllUnsafe().ContainsKey(provider.ToString());
    }

    /// <summary>
    /// Replaces a signed-in session's tokens with fresher ones, without raising <see cref="SessionChanged"/>: the user
    /// is still the same, so nothing needs to reload. Ignored after a sign-out.
    /// </summary>
    internal static void Refresh(StreamingSession session)
    {
        lock (SyncLock)
        {
            var all = ReadAllUnsafe();
            if (!all.ContainsKey(session.Provider.ToString())) return;
            all[session.Provider.ToString()] = session;
            WriteAllUnsafe(all);
        }
    }

    internal static void Clear(StreamingProvider provider)
    {
        bool removed;
        lock (SyncLock)
        {
            var all = ReadAllUnsafe();
            removed = all.Remove(provider.ToString());
            if (removed)
                WriteAllUnsafe(all);
        }
        if (removed)
            SessionChanged?.Invoke(null, provider);
    }

    // Returns a copy, which the caller may change and write back.
    private static Dictionary<string, StreamingSession> ReadAllUnsafe()
    {
        try
        {
            if (File.Exists(StorePath))
            {
                var writtenAt = File.GetLastWriteTimeUtc(StorePath);
                if (lastRead is not { } known || known.WrittenAtUtc != writtenAt)
                {
                    known = (writtenAt, Parse(Encoding.UTF8.GetString(UserDataProtection.Unprotect(File.ReadAllBytes(StorePath)))));
                    lastRead = known;
                }
                return new Dictionary<string, StreamingSession>(known.Sessions, StringComparer.Ordinal);
            }
            if (File.Exists(LegacyPlainPath))
            {
                var sessions = Parse(File.ReadAllText(LegacyPlainPath));
                if (WriteAllUnsafe(sessions)) File.Delete(LegacyPlainPath);
                return sessions;
            }
        }
        catch (Exception ex)
        {
            // An unreadable store (another user's, or damaged) means signing in again; it is never fatal.
            AppLog.Append("streaming.log", $"Could not read streaming sessions: {ex.Message}");
        }
        return new Dictionary<string, StreamingSession>(StringComparer.Ordinal);
    }

    private static Dictionary<string, StreamingSession> Parse(string json) =>
        JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringStreamingSession)
        ?? new Dictionary<string, StreamingSession>(StringComparer.Ordinal);

    // Writes through a temporary file so a crash never leaves a half-written store. Returns whether it was saved.
    private static bool WriteAllUnsafe(Dictionary<string, StreamingSession> sessions)
    {
        try
        {
            Directory.CreateDirectory(StoreFolder);
            var json = JsonSerializer.Serialize(sessions, AppJsonContext.Default.DictionaryStringStreamingSession);
            var temp = StorePath + ".tmp";
            File.WriteAllBytes(temp, UserDataProtection.Protect(Encoding.UTF8.GetBytes(json)));
            File.Move(temp, StorePath, overwrite: true);
            lastRead = null;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Could not save streaming sessions: {ex.Message}");
            return false;
        }
    }
}
