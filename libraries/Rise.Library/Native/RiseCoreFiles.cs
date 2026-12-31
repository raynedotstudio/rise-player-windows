using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rise.Library.Native;

/// <summary>
/// Which <c>rise_core</c> the app runs on: the one it came with, or a newer one that was downloaded. An installed app
/// cannot change its own files, so a downloaded core has a folder of its own, named after its version, and is loaded from
/// there at the next start. It is checked each time, and one that keeps the app from starting is not tried again.
/// </summary>
public static class RiseCoreFiles
{
    private const string Library = "rise_core.dll";
    private const string Manifest = "manifest.json";
    private const string Signature = "signature.sig";
    private const string Trying = "starting";

    private static string folder = "";
    private static bool isTrying;

    /// <summary>The version the app came with.</summary>
    public static Version BuiltIn { get; } = Version.Parse(typeof(RiseCoreFiles).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(about => about.Key == "RiseCoreVersion").Value!);

    /// <summary>The version that is loaded.</summary>
    public static Version Running { get; private set; } = BuiltIn;

    /// <summary>The version that the next start loads.</summary>
    public static Version Next { get; private set; } = BuiltIn;

    /// <summary>The downloaded version that was given up at this start, because the app did not start with it before.</summary>
    public static Version? Failed { get; private set; }

    /// <summary>Where downloaded versions go: beside the extensions.</summary>
    public static string Folder => folder;

    /// <summary>Loads the newest core there is. Call before anything else is asked of the core.</summary>
    public static void Load() => Load(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rise Media Player", "Core"));

    private static void Load(string from)
    {
        folder = from;
        if (!Directory.Exists(folder)) return;
        try
        {
            Failed = GiveUpFailed(folder);
            foreach (var version in Versions(folder).Where(version => version > BuiltIn).OrderDescending())
            {
                Try(version);
                if (Open(Path.Combine(folder, version.ToString()), version, ReleaseKey()) is not { } library)
                {
                    Tried();
                    continue;
                }
                NativeLibrary.SetDllImportResolver(typeof(RiseCoreFiles).Assembly, (name, _, _) => name == RiseNative.Lib ? library : 0);
                Running = Next = version;
                // Closing before all has started, as a second copy of the app does, is no failure.
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Tried();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The one the app came with is always there.
        }
    }

    /// <summary>Says that the app has started with the core that was loaded, and deletes the versions it no longer needs.</summary>
    public static void Started()
    {
        if (folder.Length == 0 || !Directory.Exists(folder)) return;
        Tried();
        foreach (var path in Directory.EnumerateDirectories(folder))
        {
            var isNeeded = Version.TryParse(Path.GetFileName(path), out var version) && (version == Running || version == Next) && version > BuiltIn;
            if (isNeeded) continue;
            try { Directory.Delete(path, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Has the next start load a version that was just downloaded.</summary>
    public static void Use(Version downloaded) => Next = downloaded;

    /// <summary>Has the next start load the core the app came with.</summary>
    public static void UseBuiltIn()
    {
        foreach (var version in Versions(folder)) GiveUp(folder, version);
        Next = BuiltIn;
    }

    private static Version[] Versions(string folder) => !Directory.Exists(folder) ? [] : Directory.EnumerateDirectories(folder)
        .Select(path => Version.TryParse(Path.GetFileName(path), out var version) ? version : null).OfType<Version>().ToArray();

    // The library may be in use, so it stays until it can be deleted. Without its manifest it is not loaded again.
    private static void GiveUp(string folder, Version version) => File.Delete(Path.Combine(folder, version.ToString(), Manifest));

    /// <summary>Gives up the version that an earlier start tried and never got past. That start is over when its process is.</summary>
    internal static Version? GiveUpFailed(string folder)
    {
        var note = Path.Combine(folder, Trying);
        if (!File.Exists(note)) return null;
        var words = File.ReadAllText(note).Split(' ');
        var failed = words.Length == 2 && Version.TryParse(words[0], out var version) ? version : null;
        if (failed is not null && int.TryParse(words[1], CultureInfo.InvariantCulture, out var process) && IsRise(process)) return null;
        if (failed is not null && Directory.Exists(Path.Combine(folder, failed.ToString()))) GiveUp(folder, failed);
        File.Delete(note);
        return failed;
    }

    private static bool IsRise(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            using var own = Process.GetCurrentProcess();
            return process.Id != own.Id && process.ProcessName == own.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void Try(Version version)
    {
        var note = Path.Combine(folder, Trying);
        // Another copy of the app that is starting has said so already.
        if (File.Exists(note)) return;
        File.WriteAllText(note, string.Create(CultureInfo.InvariantCulture, $"{version} {Environment.ProcessId}"));
        isTrying = true;
    }

    private static void Tried()
    {
        if (!isTrying) return;
        isTrying = false;
        try { File.Delete(Path.Combine(folder, Trying)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Checks and loads the library in a folder; null when it is not one this app can use.</summary>
    internal static nint? Open(string folder, Version version, byte[] key)
    {
        try
        {
            var path = Path.Combine(folder, Library);
            // Held open, so that what is loaded is what was checked.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!IsSigned(folder, version, file, key)) return null;
            var library = NativeLibrary.Load(path);
            return AbiOf(library) == RiseInterop.ExpectedAbiVersion ? library : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException
            or EntryPointNotFoundException or CryptographicException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static unsafe uint AbiOf(nint library) => ((delegate* unmanaged<uint>)NativeLibrary.GetExport(library, "rise_abi_version"))();

    // As rise-player-core/rise-core/src/extensions/package.rs does, which is not loaded yet.
    private static bool IsSigned(string folder, Version version, FileStream library, byte[] key)
    {
        var manifest = File.ReadAllBytes(Path.Combine(folder, Manifest));
        using var signer = RSA.Create();
        signer.ImportSubjectPublicKeyInfo(key, out _);
        if (!signer.VerifyData(manifest, File.ReadAllBytes(Path.Combine(folder, Signature)), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return false;
        using var json = JsonDocument.Parse(manifest);
        var about = json.RootElement;
        return about.GetProperty("id").GetString() == "rise-core"
            && about.GetProperty("version").GetString() == version.ToString()
            && about.GetProperty("abi").GetUInt32() == RiseInterop.ExpectedAbiVersion
            && string.Equals(about.GetProperty("files").GetProperty(Library).GetString(), Convert.ToHexString(SHA256.HashData(library)), StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] ReleaseKey()
    {
        using var key = typeof(RiseCoreFiles).Assembly.GetManifestResourceStream("release-key.der")!;
        var bytes = new byte[key.Length];
        key.ReadExactly(bytes);
        return bytes;
    }
}
