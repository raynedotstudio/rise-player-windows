using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rise.Lyrics;

// Lyric preferences the extension owns. Stored as JSON in the extension's data folder.
internal sealed class LyricsSettings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public bool InternetFallback { get; set; } = true;
    public bool InternetUntimed { get; set; } = true;
    public bool Unison { get; set; } = true;
    public bool Lrcmux { get; set; } = true;
    public bool Lrclib { get; set; } = true;
    public bool Embed { get; set; }
    public string FontFamily { get; set; } = "";
    public double FontSize { get; set; } = DefaultFontSize;
    public string FontWeight { get; set; } = DefaultFontWeight;
    public string TextAlignment { get; set; } = DefaultTextAlignment;
    public double LineSpacing { get; set; } = DefaultLineSpacing;
    public bool WordSync { get; set; } = true;
    public bool FadeInactiveLines { get; set; } = true;
    public bool ShowCredits { get; set; } = true;
    public int SyncOffsetMs { get; set; }

    public const double DefaultFontSize = 24;
    public const double MinFontSize = 12;
    public const double MaxFontSize = 48;
    public const string DefaultFontWeight = "Bold";
    public const string DefaultTextAlignment = "Left";
    public const double DefaultLineSpacing = 6;
    public const double MinLineSpacing = 0;
    public const double MaxLineSpacing = 24;
    public const int MinSyncOffsetMs = -2000;
    public const int MaxSyncOffsetMs = 2000;

    [JsonIgnore]
    public string FilePath { get; private set; } = "";

    public static LyricsSettings Load(string dataFolder)
    {
        var path = Path.Combine(dataFolder, "settings.json");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<LyricsSettings>(File.ReadAllText(path)) is { } saved)
            {
                saved.FilePath = path;
                saved.Normalize();
                return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine($"Lyrics settings could not be read: {ex.Message}");
        }
        return new LyricsSettings { FilePath = path };
    }

    public void Save()
    {
        Normalize();
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
    }

    public void ResetToDefaults()
    {
        InternetFallback = true;
        InternetUntimed = true;
        Unison = true;
        Lrcmux = true;
        Lrclib = true;
        Embed = false;
        FontFamily = "";
        FontSize = DefaultFontSize;
        FontWeight = DefaultFontWeight;
        TextAlignment = DefaultTextAlignment;
        LineSpacing = DefaultLineSpacing;
        WordSync = true;
        FadeInactiveLines = true;
        ShowCredits = true;
        SyncOffsetMs = 0;
    }

    private void Normalize()
    {
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize);
        LineSpacing = Math.Clamp(LineSpacing, MinLineSpacing, MaxLineSpacing);
        SyncOffsetMs = Math.Clamp(SyncOffsetMs, MinSyncOffsetMs, MaxSyncOffsetMs);
        FontWeight = SystemFonts.IsKnownWeight(FontWeight) ? FontWeight : DefaultFontWeight;
        TextAlignment = TextAlignment is "Left" or "Center" or "Right" ? TextAlignment : DefaultTextAlignment;
    }
}
