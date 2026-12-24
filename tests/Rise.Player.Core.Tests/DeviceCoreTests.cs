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
    public async Task Classify_TellsPlayersFromDrives()
    {
        var phone = new MediaDeviceProbe("USB#1", "Pixel 9", "Google", "Pixel 9", [], ["MS_COMP_MTP"], WpdDeviceType: 3);
        Assert.AreEqual(MediaDeviceKind.Phone, await Core.ClassifyAsync(phone));

        var drive = new MediaDeviceProbe("USBSTOR#1", "USB DISK", "Kingston", "USB DISK", [], [], IsMassStorage: true);
        Assert.IsNull(await Core.ClassifyAsync(drive));
        Assert.AreEqual(MediaDeviceKind.AppleDevice, await Core.ClassifyAsync(drive with { HasIpodControl = true }));
    }

    [TestMethod]
    public async Task Identify_UsesEveryClue()
    {
        var ipad = await Core.IdentifyAsync(new AppleDeviceClues(
            Name: "My iPad",
            Model: "iPad",
            UsbProduct: "12AB",
            Serial: "DMPC12345678",
            Firmware: "18.3",
            ModelNumber: "iPad8,11",
            Udid: "00008027-0011223344556677",
            Colour: "2",
            HardwareModel: "J420AP"));

        var expected = new AppleDeviceHardwareInfo(
            "iPad",
            "iPad Pro 12.9-inch (4th generation) (Wi-Fi)",
            "Silver",
            "18.3",
            "iPad8,11",
            "DMPC12345678",
            "J420AP",
            "00008027-0011223344556677",
            "ipad/Pro/ipad-pro-12point9-2.png");
        Assert.AreEqual(expected, ipad);
    }

    [TestMethod]
    public async Task Telemetry_ReadsStorageBatteryAndApps()
    {
        const string usage = "<plist><dict><key>TotalDiskCapacity</key><integer>1000</integer><key>AmountDataAvailable</key><integer>400</integer></dict></plist>";
        const string battery = "<plist><dict><key>BatteryCurrentCapacity</key><integer>81</integer><key>BatteryIsCharging</key><true/></dict></plist>";
        const string apps = "<plist><array><dict><key>CFBundleIdentifier</key><string>com.a</string><key>CFBundleName</key><string>A</string><key>StaticDiskUsage</key><integer>200</integer></dict></array></plist>";
        var telemetry = await Core.ReadTelemetryAsync(new AppleIosAnswers(DiskUsage: usage, Battery: battery, Apps: apps, MediaAudioBytes: 50));

        Assert.AreEqual(new AppleIosDiskUsage(1000, 400, 50, 0, 0, 200, 0, 0, 350), telemetry.Storage);
        Assert.AreEqual(new AppleIosBatteryInfo(81, true, false), telemetry.Battery);
        Assert.AreEqual(new AppleIosApp("A", "com.a", string.Empty, false), telemetry.Apps.Single());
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

            Assert.IsNull(await Core.ReadIpodNameAsync(root));
            Assert.IsTrue(await Core.RenameIpodAsync(root, "Kitchen"));
            Assert.AreEqual("Kitchen", await Core.ReadIpodNameAsync(root));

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
