using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;
using Rise.Library.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rise.App.Player.Services;

/// <summary>
/// The files of the listener's visualisers, those that are looked at before they are downloaded, and a picture of each.
/// </summary>
internal static class VisualiserLibrary
{
    private const string ExtensionId = "risems-ex-visualiser";
    private const int LargestPreset = 1024 * 1024;
    // How many files the caches keep, which is some 40 MB of pictures.
    private const int MostCached = 1500;
    // Changes when visualisers are drawn differently, so that the pictures are made again.
    private const string PictureVersion = "2";

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiseMediaPlayer", "visualisers");
    private static readonly string PictureFolder = Directory.CreateDirectory(Path.Combine(CacheFolder, "pictures")).FullName;
    private static readonly string DownloadFolder = Directory.CreateDirectory(Path.Combine(CacheFolder, "downloads")).FullName;

    // A few at a time, as each mostly waits for its shaders. The graphics card is also busy with the visualiser that plays.
    private static readonly SemaphoreSlim Drawing = new(Math.Clamp(Environment.ProcessorCount - 1, 1, 4));
    private static readonly SemaphoreSlim Downloading = new(8);

    private static string? folder;

    static VisualiserLibrary() => _ = Task.Run(() =>
    {
        Trim(PictureFolder);
        Trim(DownloadFolder);
    });

    // The one that the visualiser extension reads its presets from.
    private static string Folder => folder ??= Directory.CreateDirectory(
        Path.GetFullPath(Path.Combine(ExtensionStore.Packages.DataFolder(ExtensionId), "..", "..", "Visualisers"))).FullName;

    /// <summary>The preset's file, from the server unless it has been looked at before. Null when it could not be had.</summary>
    internal static async Task<string?> FetchAsync(OnlineVisualiser preset, CancellationToken cancellationToken = default)
    {
        var kept = Path.Combine(DownloadFolder, NameFor(preset.Url) + Path.GetExtension(preset.FileName));
        if (File.Exists(kept)) return kept;
        await Downloading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(kept)) return kept;
            var file = await StreamingShell.Client.DownloadAsync(preset.Url, LargestPreset, cancellationToken).ConfigureAwait(false);
            if (file is null) return null;
            await WriteAsync(kept, file).ConfigureAwait(false);
            return kept;
        }
        finally
        {
            Downloading.Release();
        }
    }

    /// <summary>Downloads a preset to the listener's own. False when it could not be had.</summary>
    internal static async Task<bool> InstallAsync(OnlineVisualiser preset)
    {
        if (await FetchAsync(preset).ConfigureAwait(false) is not { } file) return false;
        var installed = Path.Combine(Folder, preset.FileName);
        File.Copy(file, installed, overwrite: true);
        // Windows gives a file that was deleted a moment ago its old time back.
        File.SetCreationTimeUtc(installed, DateTime.UtcNow);
        // It looks the same, so it need not be drawn again.
        if (KeptPicture(PictureName(preset)) is { } picture) File.Copy(picture, PicturePath(PictureName(preset.FileName)), overwrite: true);
        return true;
    }

    /// <summary>When a preset came to the listener's own.</summary>
    internal static DateTime InstalledAt(string id) => File.GetCreationTimeUtc(Path.Combine(Folder, Path.GetFileName(id)));

    /// <summary>Moves a preset of the listener's to the Recycle Bin.</summary>
    internal static void Delete(string id)
    {
        var path = Path.Combine(Folder, Path.GetFileName(id));
        if (!File.Exists(path)) return;
        CoreFiles.MoveToBin([path]);
        if (File.Exists(path)) throw new IOException($"'{path}' could not be deleted.");
    }

    /// <summary>What the picture of one of the visualiser's own effects is kept as.</summary>
    internal static string PictureName(AudioVisualisation effect) => "effect-" + effect;

    /// <summary>What the picture of one of Magnetosphere's styles is kept as.</summary>
    internal static string PictureName(int style) => $"magnetosphere-{style}";

    /// <summary>What the picture of a preset is kept as. It changes with the preset's file.</summary>
    internal static string PictureName(string id)
    {
        var file = new FileInfo(Path.Combine(Folder, Path.GetFileName(id)));
        return NameFor(file.Exists ? $"{file.Name}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : id);
    }

    internal static string PictureName(OnlineVisualiser preset) => NameFor(preset.Url);

    /// <summary>The file of a picture that has been drawn before.</summary>
    internal static string? KeptPicture(string name) => File.Exists(PicturePath(name)) ? PicturePath(name) : null;

    internal static Task<string?> DrawAsync(AudioVisualisation effect, CancellationToken cancellationToken) =>
        PictureAsync(PictureName(effect), new JsonObject { ["effect"] = effect.ToString() }, cancellationToken);

    internal static Task<string?> DrawAsync(int style, CancellationToken cancellationToken) => Magnetosphere() is { } program
        ? PictureAsync(PictureName(style), new JsonObject { ["effect"] = nameof(AudioVisualisation.Custom), ["preset"] = program, ["style"] = style }, cancellationToken)
        : Task.FromResult<string?>(null);

    internal static Task<string?> DrawAsync(string id, CancellationToken cancellationToken) =>
        PictureAsync(PictureName(id), Preset(Path.Combine(Folder, Path.GetFileName(id))), cancellationToken);

    /// <summary>Draws a preset that may not have been downloaded yet.</summary>
    internal static async Task<string?> DrawAsync(OnlineVisualiser preset, CancellationToken cancellationToken) =>
        await FetchAsync(preset, cancellationToken).ConfigureAwait(false) is { } file
            ? await PictureAsync(PictureName(preset), Preset(file), cancellationToken).ConfigureAwait(false)
            : null;

    private static JsonObject Preset(string path) => new() { ["effect"] = nameof(AudioVisualisation.Custom), ["preset"] = path };

    // The copy that this process runs, as the installed one has to stay as it is.
    private static string? Magnetosphere()
    {
        var running = new DirectoryInfo(Path.GetFullPath(Path.Combine(ExtensionStore.Packages.DataFolder(ExtensionId), "..", "..", "Extensions", ".run",
            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (!running.Exists) return null;
        return running.EnumerateDirectories(ExtensionId + "*")
            .Select(copy => Path.Combine(copy.FullName, VisualiserTweaks.Magnetosphere, "VisualizerService"))
            .FirstOrDefault(File.Exists);
    }

    private static string PicturePath(string name) => Path.Combine(PictureFolder, $"{name}-{PictureVersion}.jpg");

    private static async Task<string?> PictureAsync(string name, JsonObject subject, CancellationToken cancellationToken)
    {
        var path = PicturePath(name);
        if (File.Exists(path)) return path;
        await Drawing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(path)) return path;
            var picture = await Task.Run(() => RiseVisualiser.Picture(subject.ToJsonString()), cancellationToken).ConfigureAwait(false);
            await WriteAsync(path, await EncodeAsync(picture).ConfigureAwait(false)).ConfigureAwait(false);
            return path;
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Append("visualiser.log", $"There is no picture of '{subject.ToJsonString()}': {ex.Message}");
            return null;
        }
        finally
        {
            Drawing.Release();
        }
    }

    private static async Task<byte[]> EncodeAsync(RisePicture picture)
    {
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)picture.Width, (uint)picture.Height, 96, 96, picture.Pixels);
        await encoder.FlushAsync();
        var file = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)file.Length);
        reader.ReadBytes(file);
        return file;
    }

    // Half a file is never found under its name.
    private static async Task WriteAsync(string path, byte[] content)
    {
        var part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        await File.WriteAllBytesAsync(part, content).ConfigureAwait(false);
        File.Move(part, path, overwrite: true);
    }

    private static string NameFor(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);

    private static void Trim(string cache)
    {
        try
        {
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles().OrderByDescending(file => file.LastWriteTimeUtc).Skip(MostCached))
                file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start.
        }
    }
}
