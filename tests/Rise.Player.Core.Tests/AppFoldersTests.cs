using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using Rise.Library.Native;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class AppFoldersTests
{
    [TestMethod]
    public void Folders_AreWhereTheyWere()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var here = AppFolders.Here;
        Assert.AreEqual(local, here.Local);
        Assert.AreEqual(Path.Combine(local, "RiseMediaPlayer"), here.Data);
        // The tests have no package, so these are what the app would have without one.
        Assert.AreEqual(here.Data, here.State);
        Assert.AreEqual(here.Data, here.Shared);
        // Windows can give the temporary folder by its short name, such as RUNNER~1, which GetFullPath writes out.
        Assert.AreEqual(Path.Combine(Path.GetTempPath(), "RiseMediaPlayer"), Path.GetFullPath(here.Cache));
        Assert.AreEqual(here.Cache, here.Passing);
    }

    [TestMethod]
    public void Pictures_AreKeptWhereTheyWere()
    {
        var pictures = PictureFolders.Here;
        var artwork = Path.Combine(AppFolders.Here.Data, "artwork");
        Assert.AreEqual(artwork, pictures.Albums);
        Assert.AreEqual(Path.Combine(artwork, "artists"), pictures.Artists);
        Assert.AreEqual(Path.Combine(artwork, "small"), pictures.Small);
        Assert.AreEqual(Path.Combine(AppFolders.Here.Data, "thumbnails"), pictures.Videos);
        Assert.AreEqual(artwork, pictures.For(pictures.Albums, isKept: true));
        Assert.AreEqual(Path.Combine(AppFolders.Here.Passing, "artwork-transient"), pictures.For(pictures.Albums, isKept: false));
        Assert.AreEqual(@"C:\none\logo.png", PictureFolders.LogoFor(@"C:\none\logo.png", onLight: true));
    }

    [TestMethod]
    public void AStart_BecomesAPlan()
    {
        var plan = LaunchPlan.For(new Launch([@"C:\a.rmpx", @"C:\a.mp3", @"C:\A.mp3"], "", "", []));
        CollectionAssert.AreEqual(new[] { @"C:\a.rmpx" }, plan.Packages);
        CollectionAssert.AreEqual(new[] { @"C:\a.mp3" }, plan.Targets);
        Assert.IsFalse(plan.IsSettings || plan.IsSelfTest);
        Assert.IsTrue(LaunchPlan.For(new Launch(null, "risems-settings:general", "", [])).IsSettings);
        Assert.IsTrue(LaunchPlan.For(new Launch(null, "", "", ["--self-test"])).IsSelfTest);

        var file = typeof(AppFoldersTests).Assembly.Location;
        Assert.AreEqual(new ExtensionLaunch("--amm-properties", file), LaunchPlan.For(new Launch(null, "", "", ["--amm-properties", file])).Extension);
        Assert.IsTrue(LaunchPlan.IsForMenu(["-embedding"]));
        Assert.IsFalse(LaunchPlan.IsForMenu([]));
    }

    [TestMethod]
    public void Actions_SayWhatTheyNeed()
    {
        var actions = PlaybackAction.All();
        Assert.AreEqual(35, actions.Length);
        Assert.AreEqual(new PlaybackAction("Video adjustments", "Action_Aspect_16_9", "set video-aspect-override 16:9", (int)PlaybackRequirement.Video, "16:9"),
            actions.Single(action => action.Label == "Action_Aspect_16_9"));
        Assert.AreEqual("set video-aspect-override 2.4", PlaybackAction.AspectCommand(" 2.4 "));
        Assert.IsTrue(PlaybackAction.CanRun(PlaybackRequirement.MultipleAudio, PlaybackRequirement.Audio | PlaybackRequirement.MultipleAudio, isVisualising: false));
        Assert.IsFalse(PlaybackAction.CanRun(PlaybackRequirement.MultipleAudio, PlaybackRequirement.Audio | PlaybackRequirement.MultipleAudio, isVisualising: true));
        CollectionAssert.AreEqual(new[] { 1920, 1080 }, PlaybackAction.DrawingSize(3840, 2160));
    }

    [TestMethod]
    public void FilesToShare_AreNamedAfterTheFirst()
    {
        var file = typeof(AppFoldersTests).Assembly.Location;
        var share = RiseDesktop.ToShare([@"C:\none.mp3", file], "");
        CollectionAssert.AreEqual(new[] { file }, share.Files);
        Assert.AreEqual(Path.GetFileName(file), share.Title);
    }
}
