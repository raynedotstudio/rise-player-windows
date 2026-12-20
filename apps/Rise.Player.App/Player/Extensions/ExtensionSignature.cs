using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rise.App.Player.Extensions;

// Verifies that a .rmpx package was signed by the Rise Media release key.
// The package holds signature.sig: an RSA-SHA256 signature over manifest.json's bytes. manifest.json
// lists a SHA-256 hash for every payload file, so one signature covers the whole package.
internal static class ExtensionSignature
{
    internal const string SignatureEntryName = "signature.sig";

    // Public half of the release signing key (RSA 2048, SubjectPublicKeyInfo DER, base64).
    // The matching private key is kept outside this repository.
    internal const string TrustedPublicKeyBase64 =
        "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEApGYCU9MKkGKk8Qke2gYPJjAEXJO2a1jQ7tQR/b7QcnClRoCcihz/UwGE8D/s6DO9loqr5eAD2IrVDQmpaimEUVXRfempfixDXURXZ5BBijYsuLAVZFQUi71LBueClkoEdRhWvaxRtDPYu7lpMizaTlTvmfUc9U+j8yLqt25PDqZGbY+UFkEp9eHH/OGn8rDHnFQHUJXh6rJI9moKSuPYZ1itb35xTI7vYPaxiOiQLHFeGxzXCBuifE5+1+JzvOPMyFLKgzzl4Z4OiEzD0koNQsar1nG9xGAk4P1Klg3vlXrvuwt0fLuNlOBZOEobFCUs3W4VLxRLmo1HAx0HypleLQIDAQAB";

    internal sealed class Hashes
    {
        [JsonPropertyName("files")]
        public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    // Throws InvalidDataException unless the archive carries a valid signature and matching file hashes.
    internal static void Verify(ZipArchive archive)
    {
        if (string.IsNullOrEmpty(TrustedPublicKeyBase64))
            throw new InvalidDataException("No signing key is configured, so extensions cannot be verified.");

        var signatureEntry = archive.GetEntry(SignatureEntryName)
            ?? throw new InvalidDataException("The package is not signed.");
        var manifestEntry = archive.GetEntry(ExtensionStore.ManifestName)
            ?? throw new InvalidDataException("The package isn't a valid .rmpx extension.");

        byte[] manifestBytes = ReadAll(manifestEntry);
        byte[] signature = ReadAll(signatureEntry);

        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(TrustedPublicKeyBase64), out _);
        if (!rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("The package signature is invalid.");

        // The signature covers manifest.json, so the file hashes it lists are trusted.
        var hashes = JsonSerializer.Deserialize(manifestBytes, AppJsonContext.Default.Hashes)
            ?? throw new InvalidDataException("The manifest is empty.");
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            if (entry.FullName.Equals(SignatureEntryName, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.FullName.Equals(ExtensionStore.ManifestName, StringComparison.OrdinalIgnoreCase)) continue;

            if (!hashes.Files.TryGetValue(entry.FullName, out var expected))
                throw new InvalidDataException($"'{entry.FullName}' is not listed in the signed manifest.");
            var actual = Convert.ToHexString(SHA256.HashData(ReadAll(entry)));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"'{entry.FullName}' has been modified.");
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
