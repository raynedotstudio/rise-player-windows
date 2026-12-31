using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class RiseCoreFilesTests
{
    private static readonly Version Newer = new(99, 1, 0);
    private readonly RSA key = RSA.Create(2048);
    private readonly string root = Directory.CreateTempSubdirectory("rise-core-").FullName;

    // A library that was loaded cannot be deleted while this runs. The system's temporary folder is cleared for that.
    [TestCleanup]
    public void CleanUp()
    {
        key.Dispose();
        try { Directory.Delete(root, recursive: true); }
        catch (UnauthorizedAccessException) { }
    }

    private string Keep(uint abi = RiseInterop.ExpectedAbiVersion, string id = "rise-core")
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Newer.ToString())).FullName;
        var library = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "rise_core.dll"));
        var manifest = System.Text.Encoding.UTF8.GetBytes(
            $$"""{"id":"{{id}}","version":"{{Newer}}","abi":{{abi}},"files":{"rise_core.dll":"{{Convert.ToHexStringLower(SHA256.HashData(library))}}"} }""");
        File.WriteAllBytes(Path.Combine(folder, "rise_core.dll"), library);
        File.WriteAllBytes(Path.Combine(folder, "manifest.json"), manifest);
        File.WriteAllBytes(Path.Combine(folder, "signature.sig"), key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return folder;
    }

    private nint? Open(string folder, Version? version = null) => RiseCoreFiles.Open(folder, version ?? Newer, key.ExportSubjectPublicKeyInfo());

    [TestMethod]
    public void ASignedCoreIsLoaded() => Assert.IsNotNull(Open(Keep()));

    [TestMethod]
    public void AnythingElseIsNot()
    {
        Assert.IsNull(Open(Path.Combine(root, "missing")));
        Assert.IsNull(Open(Keep(), new Version(99, 2, 0)), "another version than its folder says");
        Assert.IsNull(Open(Keep(abi: RiseInterop.ExpectedAbiVersion + 1)), "for another app");
        Assert.IsNull(Open(Keep(id: "sample")), "an extension");

        var folder = Keep();
        using (var other = RSA.Create(2048)) Assert.IsNull(RiseCoreFiles.Open(folder, Newer, other.ExportSubjectPublicKeyInfo()), "signed by another");
        using (var library = File.OpenWrite(Path.Combine(folder, "rise_core.dll"))) library.WriteByte(0);
        Assert.IsNull(Open(folder), "changed");
    }

    [TestMethod]
    public void ACoreTheAppDidNotStartWithIsGivenUp()
    {
        var folder = Keep();
        var note = Path.Combine(root, "starting");
        Assert.IsNull(RiseCoreFiles.GiveUpFailed(root));

        // No process has this number.
        File.WriteAllText(note, $"{Newer} {int.MaxValue}");
        Assert.AreEqual(Newer, RiseCoreFiles.GiveUpFailed(root));
        Assert.IsFalse(File.Exists(note));
        Assert.IsNull(Open(folder));
        Assert.IsNull(RiseCoreFiles.GiveUpFailed(root), "only once");
    }

    [TestMethod]
    public void TheVersionOfTheCoreIsKnown() => Assert.AreEqual(RiseCoreFiles.BuiltIn, RiseCoreFiles.Running);
}
