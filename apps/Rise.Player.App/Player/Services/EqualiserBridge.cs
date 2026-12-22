using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;
using Rise.App.Player.Services;
using Windows.System;

namespace Rise.App.Player;

internal sealed class EqualiserState
{
    public bool Enabled { get; set; } = true;
    public string Profile { get; set; } = "Flat";
    public string Target { get; set; } = "RiseMediaPlayer";
    public double[] Bands { get; set; } = new double[9];
    public long Revision { get; set; }
}

internal static class EqualiserBridge
{
    private static readonly string SharedStateFilePath = ResolveSharedStateFilePath();
    private static long lastKnownWriteTicks = -1;
    private static EqualiserState cachedState = new();

    private static string ResolveSharedStateFilePath()
    {
        try
        {
            var folder = ApplicationData.Current.GetPublisherCacheFolder("RiseEqualiser");
            return Path.Combine(folder.Path, "equaliser.json");
        }
        catch
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiseMediaPlayer");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "equaliser.json");
        }
    }

    internal const string ReleasesUrl = "https://github.com/raynedotstudio/risems-equaliser/releases";

    internal static readonly int[] Frequencies = { 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    internal static double[] GetPresetBands(SoundProfile profile) => profile switch
    {
        SoundProfile.BassBoost => new[] { 8.0, 6.5, 4.0, 1.5, 0.0, 0.0, 0.0, 0.0, 0.0 },
        SoundProfile.Vocal => new[] { -4.0, -2.5, 0.0, 3.0, 6.0, 6.0, 3.5, 1.0, 0.0 },
        SoundProfile.TrebleBoost => new[] { 0.0, 0.0, 0.0, 0.0, 0.0, 2.5, 5.5, 7.5, 8.0 },
        SoundProfile.NightMode => new[] { 2.5, 1.5, 0.0, 0.0, 1.5, 1.5, 0.0, -1.5, -2.5 },
        SoundProfile.Cinema => new[] { 6.0, 4.5, 2.5, 0.0, 0.0, 2.0, 3.5, 4.0, 2.5 },
        _ => new double[9]
    };

    internal static EqualiserState ReadState()
    {
        try
        {
            if (!File.Exists(SharedStateFilePath)) return cachedState;
            var writeTicks = File.GetLastWriteTimeUtc(SharedStateFilePath).Ticks;
            if (writeTicks == lastKnownWriteTicks) return cachedState;

            var json = File.ReadAllText(SharedStateFilePath);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var state = JsonSerializer.Deserialize(json, AppJsonContext.Default.EqualiserState);
                if (state != null)
                {
                    if (state.Bands == null || state.Bands.Length != 9) state.Bands = new double[9];
                    cachedState = state;
                    lastKnownWriteTicks = writeTicks;
                    return cachedState;
                }
            }
        }
        catch { }
        return cachedState;
    }

    internal static void WriteState(EqualiserState state)
    {
        try
        {
            state.Revision = DateTimeOffset.UtcNow.Ticks;
            var json = JsonSerializer.Serialize(state, AppJsonContext.Default.EqualiserState);
            var temp = SharedStateFilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, SharedStateFilePath, overwrite: true);
            cachedState = state;
            lastKnownWriteTicks = File.GetLastWriteTimeUtc(SharedStateFilePath).Ticks;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to write equaliser state: {ex.Message}");
        }
    }

    internal static string BuildMpvFilter(EqualiserState state)
    {
        if (!state.Enabled || string.Equals(state.Profile, "Off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(state.Target, "Windows", StringComparison.OrdinalIgnoreCase))
            return "";

        var filters = Frequencies
            .Select((freq, i) => (freq, gain: Math.Clamp(state.Bands[i], -12.0, 12.0)))
            .Where(x => Math.Abs(x.gain) > 0.05)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"equalizer=f={x.freq}:width_type=o:width=1.2:g={x.gain:0.##}"))
            .ToList();
        if (filters.Count == 0) return "";
        return $"lavfi=[{string.Join(",", filters)}]";
    }

    internal static async Task<bool> IsInstalledAsync()
    {
        if (!PlayerSettingsStore.Instance.IsComponentEnabled("Equaliser")) return false;
        try
        {
            var support = await Launcher.QueryUriSupportAsync(new Uri("risems-equaliser://open"), LaunchQuerySupportType.Uri);
            if (support == LaunchQuerySupportStatus.Available) return true;
        }
        catch { }
        return FindSiblingExecutable() != null;
    }

    internal static async Task LaunchAsync()
    {
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri("risems-equaliser://open"))) return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or COMException)
        {
            Debug.WriteLine($"Equaliser URI launch failed: {ex.Message}");
        }

        var exe = FindSiblingExecutable()
            ?? throw new InvalidOperationException("The Rise Player equaliser could not be started. Install it from the releases page.");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    private static string? FindSiblingExecutable()
    {
        try
        {
            var candidate = Path.Combine(AppContext.BaseDirectory, "RiseMS.Equaliser.exe");
            if (File.Exists(candidate)) return candidate;
        }
        catch { }
        return null;
    }
}
