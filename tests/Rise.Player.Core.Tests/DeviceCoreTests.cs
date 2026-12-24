using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using Rise.DeviceSupport;
using Rise.Library.Native;
using Rise.Player.Extensions;

namespace Rise.Player.Core.Tests;

// What the device extension sends to the shared logic and gets back. The logic itself is tested in native/rise-core.
[TestClass]
public sealed class DeviceCoreTests
{
    private static readonly DeviceCore Core = new(new CoreHost());

    [TestMethod]
    public async Task Watch_GivesDevicesUntilItIsStopped()
    {
        var folder = Directory.CreateTempSubdirectory("rise-icons-").FullName;
        try
        {
            var number = await Core.StartWatchAsync(folder);
            var now = await Core.WaitForDevicesAsync(number, 0);
            Assert.IsTrue(now!.Version > 0);
            await Core.RenameWatchedAsync(number, "gone", "Kitchen");
            await Core.EjectWatchedAsync(number, "gone");
            await Core.StopWatchAsync(number);
            Assert.IsNull(await Core.WaitForDevicesAsync(number, now.Version));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void Watch_AnswerIsUnderstood()
    {
        using var answer = JsonDocument.Parse("""
            {"version":3,"devices":[{"id":"a","name":"Kitchen","manufacturer":"Apple","model":"iPod","kind":"appleDevice","rootPath":"E:\\",
            "totalBytes":10,"freeBytes":4,"systemIconPath":null,"hardware":{"deviceType":"iPod","generation":"","color":"","softwareVersion":"",
            "modelNumber":"","serialNumber":"","boardName":"","udid":"","iconPath":"x.png"}}]}
            """);
        var device = DeviceCore.Take<MediaDevicesNow>(answer.RootElement)!.Devices.Single();
        Assert.AreEqual(MediaDeviceKind.AppleDevice, device.Kind);
        Assert.AreEqual("E:\\", device.RootPath);
        Assert.AreEqual(4UL, device.FreeBytes);
        Assert.AreEqual("x.png", device.Hardware!.IconPath);
    }

    [TestMethod]
    public async Task Files_OfADeviceThatIsGone()
    {
        var file = new AppleDeviceFile("gone", "none", "o1", "a.jpg");
        Assert.AreEqual(0, (await Core.FindMediaAsync("gone", "none")).Media.Count);
        Assert.IsNull(await Core.ReadPictureAsync(file));
        await Assert.ThrowsExactlyAsync<RiseCoreException>(() => Core.CopyFileAsync(file, Path.GetTempPath()));
    }

    [TestMethod]
    public async Task Ios_AnswersNothingWithoutADevice()
    {
        // Pretends to be a device that is not there. With a real one plugged in, that would answer instead.
        if (await Core.OpenDocumentsAsync("none", "com.none") is not null) Assert.Inconclusive("A device is connected.");
        Assert.IsFalse(await Core.EjectAsync("gone", null));
        var folder = Path.Combine(Path.GetTempPath(), $"rise-none-{Guid.NewGuid():N}");
        Assert.AreEqual(0, (await Core.ReadAppIconsAsync("none", ["com.none"], folder)).Count);
        var reading = await Core.ReadIosAsync("none", folder);
        if (reading.Storage is null) Assert.AreEqual(0, reading.Apps.Count);
        Assert.IsFalse(Directory.Exists(folder));
    }

    [TestMethod]
    public async Task Documents_ReportThatTheyWereClosed()
    {
        var documents = new AppleAppDocuments(Core, uint.MaxValue);
        var error = await Assert.ThrowsExactlyAsync<RiseCoreException>(() => documents.ListAsync(AppleAppDocuments.RootPath));
        Assert.AreEqual("The documents were closed.", error.Message);
        await documents.CloseAsync();
    }

    [TestMethod]
    public async Task Ipod_IsReadAndRenamed()
    {
        var root = Directory.CreateTempSubdirectory("rise-ipod-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes"));
            Directory.CreateDirectory(Path.Combine(root, "TV Shows"));
            var episode = Path.Combine(root, "TV Shows", "Pilot.mkv");
            await File.WriteAllBytesAsync(episode, new byte[3]);

            Assert.AreNotEqual("Kitchen", (await Core.ReadIpodAsync(root)).Name);
            Assert.IsTrue(await Core.RenameIpodAsync(root, "Kitchen"));

            var library = await Core.ReadIpodAsync(root);
            Assert.AreEqual("Kitchen", library.Name);
            Assert.AreEqual(new IpodMedia("Pilot", string.Empty, 0, episode, AppleDeviceMediaCategory.TvShow), library.Media.Single());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task Wallpaper_SuitsTheVersion()
    {
        string[] names = ["17.png", "18pad.png", "18phonetouch.png"];
        Assert.AreEqual("18pad.png", await Core.PickWallpaperAsync(names, "18.1", isPad: true));
        Assert.AreEqual("17.png", await Core.PickWallpaperAsync(names, "17.5", isPad: true));
        Assert.IsNull(await Core.PickWallpaperAsync([], "17.5", isPad: true));
    }

    [TestMethod]
    public void StorageText_ShowsFreeAndTotal()
    {
        Assert.AreEqual("94.04 GB free of 119.77 GB", DeviceStorageText.Summarise(119_770_000_000, 94_040_000_000));
        Assert.AreEqual("128 GB", DeviceStorageText.Summarise(128_000_000_000, null));
    }

    /// <summary>Answers as the player does, without the player.</summary>
    private sealed class CoreHost : IExtensionHost
    {
        public string DataFolder => string.Empty;

        public Task<JsonElement?> Request(string name, JsonElement? payload = null)
        {
            Assert.AreEqual("core.call", name);
            var request = payload!.Value;
            var body = request.TryGetProperty("body", out var text) ? Encoding.UTF8.GetBytes(text.GetString()!) : [];
            var answer = RiseCall.Invoke(request.GetProperty("method").GetString()!, RiseArguments.Of(request.GetProperty("args")), body, CoreJson.Default.JsonElement);
            return Task.FromResult<JsonElement?>(answer.ValueKind == JsonValueKind.Null ? null : answer);
        }

        public void Handle(string name, Func<JsonElement?, Task<JsonElement?>> handler) => throw new NotSupportedException();
        public void Raise(string name, JsonElement? payload = null) => throw new NotSupportedException();
        public void Subscribe(string name, Action<JsonElement?> callback) => throw new NotSupportedException();
        public void AttachView(string slot, object content) => throw new NotSupportedException();
        public object? Take(string name) => null;
        public void AddMenuItem(ExtensionMenuItem item) => throw new NotSupportedException();
    }
}
