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

// What the device extension sends to the shared logic and gets back. The logic itself is tested in rise-player-core/rise-core.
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
            Assert.IsFalse(await Core.RenameAsync(number, "gone", "Kitchen"));
            Assert.IsFalse(await Core.EjectAsync(number, "gone"));
            Assert.IsNull(await Core.ReadDetailsAsync(number, "gone", folder));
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
            "totalBytes":10,"freeBytes":4,"picture":"p.png","about":{"model":"iPod","family":"iPod","isIos":false,"isPad":false,"platform":""},"hardware":{"deviceType":"iPod","generation":"","color":"","softwareVersion":"",
            "modelNumber":"","serialNumber":"","boardName":"","udid":"","iconPath":"x.png"}}],"gone":[{"id":"b","rootPath":null}]}
            """);
        var now = DeviceCore.Take<MediaDevicesNow>(answer.RootElement)!;
        Assert.AreEqual(new MediaDeviceGone("b", null), now.Gone.Single());
        var device = now.Devices.Single();
        Assert.AreEqual(MediaDeviceKind.AppleDevice, device.Kind);
        Assert.AreEqual("E:\\", device.RootPath);
        Assert.AreEqual(4UL, device.FreeBytes);
        Assert.AreEqual("p.png", device.Picture);
        Assert.AreEqual("iPod", device.About!.Family);
    }

    [TestMethod]
    public void Details_AreUnderstood()
    {
        using var answer = JsonDocument.Parse("""
            {"name":"Kitchen","build":"24D60","wallpaper":null,"music":[{"title":"A","subtitle":"B","durationMs":5,"path":"E:\\a.mp3","id":null,"name":""}],
            "movies":[],"tvShows":[],"photos":[],"apps":[{"name":"VLC","bundleId":"vlc","version":"1","sharesFiles":true}],
            "battery":{"levelPercent":50,"isCharging":true,"externalConnected":true},"space":{"total":10,"free":4},
            "storage":[{"kind":"audio","bytes":6,"percent":60}]}
            """);
        var details = DeviceCore.Take<AppleDeviceDetails>(answer.RootElement)!;
        Assert.AreEqual(new AppleDeviceItem("A", "B", 5, "E:\\a.mp3", null, ""), details.Music.Single());
        Assert.AreEqual(new AppleDeviceSpace(10, 4), details.Space);
        Assert.AreEqual(new AppleDevicePart(AppleDevicePartKind.Audio, 6, 60), details.Storage.Single());
        Assert.IsTrue(details.Apps.Single().SharesFiles && details.Battery!.IsCharging);
    }

    [TestMethod]
    public async Task Files_OfADeviceThatIsGone()
    {
        var file = new AppleDeviceFile("gone", "none", "o1", "a.jpg");
        Assert.IsNull(await Core.ReadPictureAsync(file));
        await Assert.ThrowsExactlyAsync<RiseCoreException>(() => Core.OpenFileAsync(file));
    }

    [TestMethod]
    public async Task Ios_AnswersNothingWithoutADevice()
    {
        // Pretends to be a device that is not there. With a real one plugged in, that would answer instead.
        if (await Core.OpenDocumentsAsync("none", "com.none") is not null) Assert.Inconclusive("A device is connected.");
        var folder = Path.Combine(Path.GetTempPath(), $"rise-none-{Guid.NewGuid():N}");
        Assert.AreEqual(0, (await Core.ReadAppIconsAsync("none", ["com.none"], folder)).Count);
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
