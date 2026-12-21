using System.IO.Compression;

namespace Rise.App.Player.Extensions;

// Verifies that a .rmpx package, or an installed extension folder, was signed by the Rise Media release key.
// The checks themselves live in ExtensionPackage (Rise.Player.Core), where they are unit tested.
internal static class ExtensionSignature
{
    internal const string SignatureEntryName = ExtensionPackage.SignatureName;

    // Public half of the release signing key (RSA 2048, SubjectPublicKeyInfo DER, base64).
    // The matching private key is kept outside this repository.
    internal const string TrustedPublicKeyBase64 =
        "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEApGYCU9MKkGKk8Qke2gYPJjAEXJO2a1jQ7tQR/b7QcnClRoCcihz/UwGE8D/s6DO9loqr5eAD2IrVDQmpaimEUVXRfempfixDXURXZ5BBijYsuLAVZFQUi71LBueClkoEdRhWvaxRtDPYu7lpMizaTlTvmfUc9U+j8yLqt25PDqZGbY+UFkEp9eHH/OGn8rDHnFQHUJXh6rJI9moKSuPYZ1itb35xTI7vYPaxiOiQLHFeGxzXCBuifE5+1+JzvOPMyFLKgzzl4Z4OiEzD0koNQsar1nG9xGAk4P1Klg3vlXrvuwt0fLuNlOBZOEobFCUs3W4VLxRLmo1HAx0HypleLQIDAQAB";

    // Verifies the archive and extracts only the signed files into an empty folder. Throws InvalidDataException.
    internal static ExtensionPackage.Verified Install(ZipArchive archive, string folder) =>
        ExtensionPackage.Install(archive, TrustedPublicKeyBase64, folder);

    // Throws InvalidDataException unless the archive carries a valid signature and matching file hashes.
    internal static ExtensionPackage.Verified Verify(ZipArchive archive) =>
        ExtensionPackage.Verify(archive, TrustedPublicKeyBase64);

    // Throws InvalidDataException unless an installed folder still matches its signed manifest.
    internal static ExtensionPackage.Verified VerifyFolder(string folder) =>
        ExtensionPackage.VerifyFolder(folder, TrustedPublicKeyBase64);
}
