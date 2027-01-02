using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using Rise.Library.Native;

namespace Rise.Player.Core.Tests;

// The checks themselves are tested in rise-player-core/rise-core/src/extensions. These use the packages the player ships.
[TestClass]
public sealed class ExtensionPackagesTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"rise-extensions-{Guid.NewGuid():N}");
    private readonly List<string> log = [];
    private ExtensionPackages packages = null!;

    [TestInitialize]
    public void Open() => packages = new ExtensionPackages(Path.Combine(folder, "Extensions"), log.Add);

    [TestCleanup]
    public void Clean()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }

    private static string Lyrics()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Directory.Packages.props"))) root = root.Parent!;
        return Path.Combine(root.FullName, "apps", "Rise.Player.App", "BundledExtensions", "risems-ex-lyrics.rmpx");
    }

    [TestMethod]
    public void AShippedPackageIsInstalledPreparedAndRemoved()
    {
        var read = packages.Read(Lyrics());
        var installed = packages.Install(Lyrics());
        Assert.AreEqual(read!.Id, installed.Id);
        Assert.AreEqual(installed, packages.Installed().Single());

        var starting = packages.Start().Single();
        Assert.AreEqual(installed.Id, starting.Id);
        var prepared = starting.Prepared!;
        Assert.AreEqual(ExtensionRuntime.Dotnet, prepared.Runtime);
        Assert.IsTrue(File.Exists(Path.Combine(prepared.Folder, prepared.Entry)));

        Assert.AreEqual(ExtensionRemoval.Removed, packages.Remove(installed.Id).Outcome);
        Assert.AreEqual(ExtensionRemoval.NotFound, packages.Remove(installed.Id).Outcome);
        Assert.AreEqual(0, packages.Installed().Count);
        Assert.AreEqual(0, log.Count);
    }

    [TestMethod]
    public void AnExtensionRemovedFromAnEarlierInstallComesBack()
    {
        var bundled = Path.GetDirectoryName(Lyrics())!;
        packages.ForgetRemovedBefore(DateTime.UtcNow);
        var id = packages.Install(Lyrics()).Id;
        packages.Remove(id);
        var marker = Path.Combine(folder, "Extensions", id + ".removed");
        var removed = File.GetLastWriteTimeUtc(marker);

        packages.ForgetRemovedBefore(removed.AddMinutes(-1));
        packages.InstallBundled(bundled);
        Assert.IsFalse(packages.Installed().Any(extension => extension.Id == id));

        packages.ForgetRemovedBefore(removed.AddMinutes(1));
        packages.InstallBundled(bundled);
        Assert.IsTrue(packages.Installed().Any(extension => extension.Id == id));
        Assert.AreEqual(0, log.Count);
    }

    [TestMethod]
    public void AnUnsignedPackageIsRefusedInWords()
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "a.rmpx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
            writer.Write("""{"id":"a","name":"A","version":"1.0","apiVersion":2,"entry":"a.dll"}""");
        Assert.AreEqual("A", packages.Read(path)!.Name);
        var refused = Assert.ThrowsExactly<RiseCoreException>(() => packages.Install(path));
        Assert.AreEqual("The package is not signed.", refused.Message);
        Assert.IsNull(packages.Read(typeof(ExtensionPackagesTests).Assembly.Location));
        Assert.ThrowsExactly<RiseCoreException>(() => packages.DataFolder("../a"));
    }

    [TestMethod]
    public void ReadsGlyphs()
    {
        Assert.AreEqual("\uE8D6", ExtensionPackages.Glyph("&#xE8D6;"));
        Assert.AreEqual("\uE8D6", ExtensionPackages.Glyph("0xe8d6"));
        Assert.IsNull(ExtensionPackages.Glyph("D800"));
        Assert.IsNull(ExtensionPackages.Glyph(null));
    }
}
