using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rise.App.Player;

// Verifies and extracts signed .rmpx extension packages.
// signature.sig is an RSA-SHA256 signature over manifest.json's bytes, and manifest.json lists a SHA-256 hash for
// every payload file, so one signature covers the whole package. Install folders are written only from verified
// bytes, and an installed folder is checked again before its code is loaded.
internal static class ExtensionPackage
{
    internal const string ManifestName = "manifest.json";
    internal const string SignatureName = "signature.sig";

    private static readonly string[] ReservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    // The signed manifest's bytes and the payload hashes they list. Paths use '/' and compare case-insensitively.
    internal sealed record Verified(byte[] ManifestBytes, byte[] Signature, IReadOnlyDictionary<string, string> Files);

    // Verifies the archive, then extracts manifest.json, signature.sig and the files listed in the signed manifest
    // into an empty folder. Nothing is written unless the whole package verifies.
    internal static Verified Install(ZipArchive archive, string publicKeyBase64, string folder)
    {
        var package = Verify(archive, publicKeyBase64);
        Extract(archive, package, folder);
        return package;
    }

    // Throws InvalidDataException unless the archive carries a valid signature, every file in it is listed in the
    // signed manifest with a matching hash, no two entries map to the same file on disk, and the entry is signed.
    internal static Verified Verify(ZipArchive archive, string publicKeyBase64)
    {
        // Windows file names are case-insensitive, so two entries that differ only in case would extract to one file.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (IsDirectory(entry)) continue;
            if (!IsSafeRelativePath(entry.FullName))
                throw new InvalidDataException($"The package contains an unsafe path: '{entry.FullName}'.");
            if (!names.Add(entry.FullName))
                throw new InvalidDataException($"The package contains '{entry.FullName}' more than once.");
        }

        // Exact names only: a case variant such as MANIFEST.JSON is not accepted in place of manifest.json.
        var manifestEntry = FindExact(archive, ManifestName)
            ?? throw new InvalidDataException("The package isn't a valid .rmpx extension.");
        var signatureEntry = FindExact(archive, SignatureName)
            ?? throw new InvalidDataException("The package is not signed.");

        var manifestBytes = ReadAll(manifestEntry);
        var signature = ReadAll(signatureEntry);
        var files = VerifyManifest(manifestBytes, signature, publicKeyBase64);

        foreach (var entry in archive.Entries)
        {
            if (IsDirectory(entry) || IsControlFile(entry.FullName)) continue;
            using var stream = entry.Open();
            CheckHash(files, entry.FullName, SHA256.HashData(stream));
        }

        return new Verified(manifestBytes, signature, files);
    }

    // Writes a verified package into an empty folder. manifest.json and signature.sig are written from the verified
    // bytes; every other file must be listed in the signed manifest and is hashed again as it is written.
    internal static void Extract(ZipArchive archive, Verified package, string folder)
    {
        var root = Path.GetFullPath(folder);
        Directory.CreateDirectory(root);
        WriteNew(Path.Combine(root, ManifestName), package.ManifestBytes);
        WriteNew(Path.Combine(root, SignatureName), package.Signature);

        foreach (var entry in archive.Entries)
        {
            if (IsDirectory(entry) || IsControlFile(entry.FullName)) continue;
            if (!package.Files.ContainsKey(entry.FullName))
                throw new InvalidDataException($"'{entry.FullName}' is not listed in the signed manifest.");

            var destination = DestinationPath(root, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            byte[] bytes = ReadAll(entry);
            CheckHash(package.Files, entry.FullName, SHA256.HashData(bytes));
            WriteNew(destination, bytes);
        }
    }

    // Checks an installed (or shadow-copied) folder before its code is loaded: manifest.json must still carry a valid
    // signature, and every file in the folder must be listed in it with a matching hash. Listed files may be absent, as
    // builds for other architectures are not copied.
    internal static Verified VerifyFolder(string folder, string publicKeyBase64)
    {
        var root = Path.GetFullPath(folder);
        var manifestPath = Path.Combine(root, ManifestName);
        var signaturePath = Path.Combine(root, SignatureName);
        if (!File.Exists(manifestPath)) throw new InvalidDataException("The extension has no manifest.");
        if (!File.Exists(signaturePath)) throw new InvalidDataException("The extension is not signed.");

        var manifestBytes = File.ReadAllBytes(manifestPath);
        var signature = File.ReadAllBytes(signaturePath);
        var files = VerifyManifest(manifestBytes, signature, publicKeyBase64);

        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            if (IsControlFile(relative)) continue;
            // Hashed as it is read: some files are tens of megabytes, too large to hold in memory at every start.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            CheckHash(files, relative, SHA256.HashData(stream));
        }

        return new Verified(manifestBytes, signature, files);
    }

    // Checks the signature over the manifest and returns the payload hashes it lists.
    private static Dictionary<string, string> VerifyManifest(byte[] manifestBytes, byte[] signature, string publicKeyBase64)
    {
        if (string.IsNullOrEmpty(publicKeyBase64))
            throw new InvalidDataException("No signing key is configured, so extensions cannot be verified.");

        using (var rsa = RSA.Create())
        {
            rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            if (!rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("The package signature is invalid.");
        }

        // The signature covers manifest.json, so what it lists is trusted. It is still checked, so a mistake in a
        // signed package cannot put a file where the manifest or signature belongs.
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? entryName = null;
        try
        {
            using var document = JsonDocument.Parse(manifestBytes);
            var rootElement = document.RootElement;
            if (rootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The manifest is not valid.");
            if (rootElement.TryGetProperty("entry", out var entryElement) && entryElement.ValueKind == JsonValueKind.String)
                entryName = entryElement.GetString();
            if (rootElement.TryGetProperty("files", out var filesElement))
            {
                if (filesElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("The manifest's file list is not valid.");
                foreach (var file in filesElement.EnumerateObject())
                {
                    if (file.Value.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException($"The manifest's hash for '{file.Name}' is not valid.");
                    if (!IsSafeRelativePath(file.Name) || IsControlFile(file.Name))
                        throw new InvalidDataException($"The manifest lists an unsafe path: '{file.Name}'.");
                    if (!files.TryAdd(file.Name, file.Value.GetString()!))
                        throw new InvalidDataException($"The manifest lists '{file.Name}' more than once.");
                }
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The manifest is not valid JSON.", ex);
        }

        // The assembly the host loads must be one of the signed files, at the root or under arch/<rid>/.
        if (string.IsNullOrEmpty(entryName)
            || !files.Keys.Any(name => name.Equals(entryName, StringComparison.OrdinalIgnoreCase)
                || (name.StartsWith("arch/", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith("/" + entryName, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException($"The package's entry '{entryName}' is not listed in the signed manifest.");

        return files;
    }

    private static void CheckHash(IReadOnlyDictionary<string, string> files, string name, byte[] sha256)
    {
        if (!files.TryGetValue(name, out var expected))
            throw new InvalidDataException($"'{name}' is not listed in the signed manifest.");
        var actual = Convert.ToHexString(sha256);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"'{name}' has been modified.");
    }

    // A relative path made of plain file names joined by '/', which Windows will not rewrite into a different file:
    // no '..', no backslashes, no drive or stream colons, no trailing dots or spaces and no device names.
    internal static bool IsSafeRelativePath(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('\\') || name.Contains(':')) return false;
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var segment in name.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..") return false;
            if (segment.EndsWith('.') || segment.EndsWith(' ') || segment.StartsWith(' ')) return false;
            if (segment.IndexOfAny(invalid) >= 0 || segment.Any(char.IsControl)) return false;
            var stem = segment.Split('.')[0].TrimEnd();
            if (ReservedDeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static bool IsControlFile(string name) =>
        name.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)
        || name.Equals(SignatureName, StringComparison.OrdinalIgnoreCase);

    private static bool IsDirectory(ZipArchiveEntry entry) => entry.FullName.EndsWith('/');

    private static ZipArchiveEntry? FindExact(ZipArchive archive, string name) =>
        archive.Entries.SingleOrDefault(e => string.Equals(e.FullName, name, StringComparison.Ordinal));

    private static string DestinationPath(string root, string name)
    {
        var destination = Path.GetFullPath(Path.Combine(root, name));
        if (!destination.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The package contains an unsafe path.");
        return destination;
    }

    // CreateNew: a second write to the same file fails instead of replacing what was already written.
    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
