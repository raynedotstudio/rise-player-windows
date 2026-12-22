using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Windows.Storage;

namespace Rise.App.Player.Services;

// A saved playlist is a reference to a playlist file on disk plus an optional cover image and description.
public sealed record SavedPlaylist(string Name, string FilePath, string? CoverPath = null, string? Description = null);

// A playlist card's summary. Track count and runtime come from the playlist file and the library index.
public sealed record PlaylistSummary(SavedPlaylist Playlist, int TrackCount, TimeSpan Duration)
{
    public string Name => Playlist.Name;
}

// Persists saved playlists in the settings file as tab-separated name, path, optional cover path and optional description.
internal static class PlaylistStore
{
    private const string Key = "Library.SavedPlaylists";
    private const char FieldSeparator = '\t';
    private const char RecordSeparator = '\n';

    public static event Action? Changed;

    // Playlists created inside the app are written here. Imported playlists keep their original location.
    public static string FolderPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Playlists");

    public static string CoversFolder => Path.Combine(FolderPath, ".covers");

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "Playlist" : clean;
    }

    // A path for a new playlist of this name that no file has yet, so a second "Party" never replaces the first.
    public static string FreePath(string name)
    {
        var safeName = SafeFileName(name);
        var path = Path.Combine(FolderPath, $"{safeName}.m3u8");
        for (var number = 2; File.Exists(path); number++)
            path = Path.Combine(FolderPath, $"{safeName} ({number}).m3u8");
        return path;
    }

    public static IReadOnlyList<SavedPlaylist> Load()
    {
        try
        {
            if (PlayerSettings.Store.GetString(Key) is not { Length: > 0 } raw)
                return Array.Empty<SavedPlaylist>();

            return raw.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(Parse)
                .Where(playlist => playlist is not null)
                .Select(playlist => playlist!)
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not load playlists: {ex}");
            return Array.Empty<SavedPlaylist>();
        }
    }

    public static void Add(SavedPlaylist playlist)
    {
        var playlists = Load().Where(existing => !string.Equals(existing.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase)).Append(playlist);
        Save(playlists);
    }

    public static void Remove(SavedPlaylist playlist)
    {
        var existing = Load().FirstOrDefault(p => string.Equals(p.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase));
        Save(Load().Where(p => !string.Equals(p.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase)));
        if (existing?.CoverPath is { } cover) TryDelete(cover);
    }

    // Renames the saved reference only. The playlist file keeps its path, so files on disk are untouched.
    public static void Rename(SavedPlaylist playlist, string name)
    {
        Save(Load().Select(existing => string.Equals(existing.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase)
            ? existing with { Name = name }
            : existing));
    }

    // Updates the saved description. Empty clears it.
    public static SavedPlaylist SetDescription(SavedPlaylist playlist, string? description)
    {
        var clean = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        var updated = playlist with { Description = clean };
        Save(Load().Select(existing => string.Equals(existing.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase)
            ? updated
            : existing));
        return updated;
    }

    // Copies a user-picked image into the app's playlist cover folder and stores its path.
    // A null source clears the custom cover so the collage is shown again.
    public static SavedPlaylist SetCover(SavedPlaylist playlist, string? sourcePath)
    {
        string? coverPath = null;
        if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
        {
            Directory.CreateDirectory(CoversFolder);
            var extension = Path.GetExtension(sourcePath);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(playlist.FilePath)))[..16];
            coverPath = Path.Combine(CoversFolder, hash + extension.ToLowerInvariant());
            File.Copy(sourcePath, coverPath, overwrite: true);
        }

        var updated = playlist with { CoverPath = coverPath };
        Save(Load().Select(existing => string.Equals(existing.FilePath, playlist.FilePath, StringComparison.OrdinalIgnoreCase)
            ? updated
            : existing));

        if (!string.IsNullOrEmpty(playlist.CoverPath) &&
            !string.Equals(playlist.CoverPath, coverPath, StringComparison.OrdinalIgnoreCase))
            TryDelete(playlist.CoverPath);
        return updated;
    }

    private static void Save(IEnumerable<SavedPlaylist> playlists)
    {
        try
        {
            var lines = playlists.Select(p =>
            {
                var fields = new List<string> { Escape(p.Name), Escape(p.FilePath) };
                if (!string.IsNullOrEmpty(p.CoverPath)) fields.Add(Escape(p.CoverPath));
                if (!string.IsNullOrEmpty(p.Description))
                {
                    while (fields.Count < 3) fields.Add(string.Empty);
                    fields.Add(Escape(p.Description));
                }
                return string.Join(FieldSeparator, fields);
            }).ToArray();
            if (lines.Length == 0) PlayerSettings.Store.Remove(Key);
            else PlayerSettings.Store.Set(Key, string.Join(RecordSeparator, lines));
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Append("settings.log", $"Could not save playlists: {ex}");
        }
    }

    private static SavedPlaylist? Parse(string line)
    {
        var parts = line.Split(FieldSeparator);
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;
        var name = Unescape(parts[0]);
        var filePath = Unescape(parts[1]);
        var cover = parts.Length >= 3 && parts[2].Length > 0 ? Unescape(parts[2]) : null;
        var description = parts.Length >= 4 && parts[3].Length > 0 ? Unescape(parts[3]) : null;
        return new SavedPlaylist(name, filePath, cover, description);
    }

    // Keeps tabs and newlines in names and descriptions from breaking the line-based settings format.
    private static string Escape(string value) => value
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace("\t", "%09", StringComparison.Ordinal)
        .Replace("\r", "%0D", StringComparison.Ordinal)
        .Replace("\n", "%0A", StringComparison.Ordinal);

    private static string Unescape(string value) => value
        .Replace("%0A", "\n", StringComparison.Ordinal)
        .Replace("%0D", "\r", StringComparison.Ordinal)
        .Replace("%09", "\t", StringComparison.Ordinal)
        .Replace("%25", "%", StringComparison.Ordinal);

    private static void TryDelete(string path)
    {
        try
        {
            if (path.StartsWith(CoversFolder, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
