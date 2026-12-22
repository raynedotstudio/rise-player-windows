using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class ExtensionPackageTests
{
    private const string EntryDll = "Sample.Extension.dll";
    private static readonly byte[] GoodDll = Encoding.ASCII.GetBytes("MZ signed extension");
    private static readonly byte[] EvilDll = Encoding.ASCII.GetBytes("MZ unsigned payload");

    private static RSA signingKey = null!;
    private static string publicKey = null!;
    private string folder = null!;

    [ClassInitialize]
    public static void CreateKey(TestContext _)
    {
        signingKey = RSA.Create(2048);
        publicKey = Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo());
    }

    [ClassCleanup]
    public static void DisposeKey() => signingKey.Dispose();

    [TestInitialize]
    public void CreateFolder() =>
        folder = Path.Combine(Path.GetTempPath(), "rise-rmpx-tests", Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void DeleteFolder()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    [TestMethod]
    public void Install_SignedPackage_ExtractsSignedFiles()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll));

        ExtensionPackage.Install(archive, publicKey, folder);

        CollectionAssert.AreEqual(GoodDll, File.ReadAllBytes(Path.Combine(folder, EntryDll)));
        CollectionAssert.AreEqual(manifest, File.ReadAllBytes(Path.Combine(folder, "manifest.json")));
        ExtensionPackage.VerifyFolder(folder, publicKey);
    }

    [TestMethod]
    public void Install_DuplicateManifest_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        var forged = ForgedManifest("signature.sig");
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            ("manifest.json", forged));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_CaseVariantManifest_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            ("MANIFEST.JSON", ForgedManifest(EntryDll)));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_DllHiddenInCaseVariantSignature_IsRefused()
    {
        // The attack: a forged MANIFEST.JSON points the entry at signature.sig, and SIGNATURE.SIG holds a DLL.
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            ("MANIFEST.JSON", ForgedManifest("signature.sig")), ("SIGNATURE.SIG", EvilDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_DuplicateSignature_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            ("signature.sig", EvilDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_OnlyCaseVariantManifest_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("Manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_CaseVariantPayloadDuplicate_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            (EntryDll.ToUpperInvariant(), EvilDll));

        AssertRefused(archive);
    }

    [TestMethod]
    [DataRow("manifest.json.")]
    [DataRow("manifest.json ")]
    [DataRow("signature.sig::$DATA")]
    [DataRow("sub\\..\\manifest.json")]
    [DataRow("../escape.dll")]
    [DataRow("NUL.dll")]
    public void Install_EntryNameWindowsWouldRewrite_IsRefused(string name)
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            (name, EvilDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_UnlistedOrTamperedFile_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using (var unlisted = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll),
            ("Extra.dll", EvilDll)))
            AssertRefused(unlisted);
        using (var tampered = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, EvilDll)))
            AssertRefused(tampered);
    }

    [TestMethod]
    public void Install_EntryNotSigned_IsRefused()
    {
        var (manifest, signature) = SignedManifest("Other.dll", new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_SignedManifestListingSignatureFile_IsRefused()
    {
        var (manifest, signature) = SignedManifest(EntryDll,
            new() { [EntryDll] = GoodDll, ["SIGNATURE.SIG"] = EvilDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll));

        AssertRefused(archive);
    }

    [TestMethod]
    public void Install_UnsignedPackage_IsRefused()
    {
        var (manifest, _) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using (var missing = Zip(("manifest.json", manifest), (EntryDll, GoodDll)))
            AssertRefused(missing);
        using (var wrong = Zip(("manifest.json", manifest), ("signature.sig", EvilDll), (EntryDll, GoodDll)))
            AssertRefused(wrong);
    }

    [TestMethod]
    public void VerifyFolder_ReplacedManifest_IsRefused()
    {
        InstallGood();
        File.WriteAllBytes(Path.Combine(folder, "manifest.json"), ForgedManifest("signature.sig"));

        Assert.ThrowsExactly<InvalidDataException>(() => ExtensionPackage.VerifyFolder(folder, publicKey));
    }

    [TestMethod]
    public void VerifyFolder_ChangedOrAddedDll_IsRefused()
    {
        InstallGood();
        File.WriteAllBytes(Path.Combine(folder, "Extra.dll"), EvilDll);
        Assert.ThrowsExactly<InvalidDataException>(() => ExtensionPackage.VerifyFolder(folder, publicKey));

        File.Delete(Path.Combine(folder, "Extra.dll"));
        File.WriteAllBytes(Path.Combine(folder, EntryDll), EvilDll);
        Assert.ThrowsExactly<InvalidDataException>(() => ExtensionPackage.VerifyFolder(folder, publicKey));
    }

    // Only the build for the running process is copied before a load, so the others are listed but absent.
    [TestMethod]
    public void VerifyFolder_WithoutOtherArchitectures_StillChecksWhatIsThere()
    {
        const string own = "arch/win-arm64/" + EntryDll, other = "arch/win-x64/" + EntryDll;
        var (manifest, signature) = SignedManifest(EntryDll, new() { [own] = GoodDll, [other] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (own, GoodDll), (other, GoodDll));
        ExtensionPackage.Install(archive, publicKey, folder);
        Directory.Delete(Path.Combine(folder, "arch", "win-x64"), true);

        ExtensionPackage.VerifyFolder(folder, publicKey);

        File.WriteAllBytes(Path.Combine(folder, "arch", "win-arm64", EntryDll), EvilDll);
        Assert.ThrowsExactly<InvalidDataException>(() => ExtensionPackage.VerifyFolder(folder, publicKey));
    }

    private void InstallGood()
    {
        var (manifest, signature) = SignedManifest(EntryDll, new() { [EntryDll] = GoodDll });
        using var archive = Zip(("manifest.json", manifest), ("signature.sig", signature), (EntryDll, GoodDll));
        ExtensionPackage.Install(archive, publicKey, folder);
    }

    // Install must throw and must not have written anything.
    private void AssertRefused(ZipArchive archive)
    {
        Assert.ThrowsExactly<InvalidDataException>(() => ExtensionPackage.Install(archive, publicKey, folder));
        Assert.IsFalse(Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(),
            "A refused package must not write any files.");
    }

    private static (byte[] Manifest, byte[] Signature) SignedManifest(string entry, Dictionary<string, byte[]> files)
    {
        var manifest = ManifestJson(entry, files.ToDictionary(f => f.Key, f => Convert.ToHexString(SHA256.HashData(f.Value))));
        var signature = signingKey.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return (manifest, signature);
    }

    // An attacker-written manifest: it cannot be signed, so it lists whatever it likes.
    private static byte[] ForgedManifest(string entry) =>
        ManifestJson(entry, new() { [entry] = Convert.ToHexString(SHA256.HashData(EvilDll)) });

    private static byte[] ManifestJson(string entry, Dictionary<string, string> hashes) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["id"] = "sample",
            ["name"] = "Sample",
            ["version"] = "1.0.0",
            ["apiVersion"] = 2,
            ["entry"] = entry,
            ["files"] = hashes,
        });

    // Builds the archive in memory. ZipArchive allows duplicate and case-variant names, as a crafted file can.
    private static ZipArchive Zip(params (string Name, byte[] Content)[] entries)
    {
        var buffer = new MemoryStream();
        using (var writer = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var stream = writer.CreateEntry(name).Open();
                stream.Write(content);
            }
        }
        buffer.Position = 0;
        return new ZipArchive(buffer, ZipArchiveMode.Read);
    }
}
