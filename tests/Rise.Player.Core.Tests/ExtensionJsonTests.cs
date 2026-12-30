using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using Rise.DeviceSupport;
using Rise.Library.Native;
using Rise.Lyrics;
using Rise.Player.Extensions;

namespace Rise.Player.Core.Tests;

// The extensions read their texts and JSON with code made for just that. It has to understand what .NET's own would.
[TestClass]
public sealed class ExtensionJsonTests
{
    [TestMethod]
    public void Texts_AreThoseOfTheFile()
    {
        AssertTexts(typeof(LyricsCore).Assembly, "risems-ex-lyrics.Strings.en-US.Resources.resw", Rise.Lyrics.ResourceStrings.Get);
        AssertTexts(typeof(DeviceCore).Assembly, "risems_ex_device_support.Strings.en-US.Resources.resw", Rise.DeviceSupport.ResourceStrings.Get);
    }

    [TestMethod]
    public async Task Lyrics_AreReadFromAFile()
    {
        var folder = Directory.CreateTempSubdirectory("rise-lyrics-").FullName;
        try
        {
            var song = Path.Combine(folder, "song.mp3");
            await File.WriteAllBytesAsync(song, []);
            await File.WriteAllTextAsync(Path.ChangeExtension(song, ".lrc"), "[00:12.00]Line \"one\"\n[00:15.50]Line two\n");
            var core = new LyricsCore(new Host(folder));
            var own = await core.ReadAsync(new Song(song, "Song", "", ""), core.Settings);
            Assert.IsFalse(own.LooksFurther, "it has timed lyrics of its own");
            var sheet = own.Sheet;
            Assert.IsTrue(sheet.IsTimed);
            Assert.AreEqual("Line \"one\"\nLine two", sheet.Text);
            var lines = sheet.Rows.Where(row => row.Kind == LyricRowKind.Line).ToArray();
            CollectionAssert.AreEqual(new long[] { 12_000, 15_500 }, lines.Select(row => row.StartMs).ToArray());
            Assert.IsTrue(sheet.Rows.Any(row => row.Kind == LyricRowKind.Interlude));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public async Task LyricsSettings_AreKeptAndGiven()
    {
        var folder = Directory.CreateTempSubdirectory("rise-lyrics-").FullName;
        try
        {
            // As a version before this one wrote it, with a setting left out.
            await File.WriteAllTextAsync(Path.Combine(folder, "settings.json"), """{ "FontFamily": "Georgia", "FontSize": 30.5, "Embed": true, "SyncOffsetMs": -250 }""");
            var host = new Host(folder);
            new LyricsExtension().Initialize(host);
            var given = (await host.Handlers["lyrics.settings.get"](null))!.Value;
            Assert.AreEqual("Georgia", given.GetProperty("fontFamily").GetString());
            Assert.AreEqual(30.5, given.GetProperty("fontSize").GetDouble());
            Assert.AreEqual(-250, given.GetProperty("syncOffsetMs").GetInt32());
            Assert.IsTrue(given.GetProperty("embed").GetBoolean());
            Assert.IsTrue(given.GetProperty("wordSync").GetBoolean());
            // The weight is also given as a number, which is not kept.
            Assert.AreEqual(700, given.GetProperty("weight").GetInt32());
            Assert.AreEqual(16, given.EnumerateObject().Count());

            await host.Handlers["lyrics.settings.set"](JsonDocument.Parse("""{ "fontSize": 18 }""").RootElement);
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "settings.json")));
            Assert.AreEqual(18, saved.RootElement.GetProperty("FontSize").GetDouble());
            Assert.AreEqual("Georgia", saved.RootElement.GetProperty("FontFamily").GetString());
            Assert.AreEqual(15, saved.RootElement.EnumerateObject().Count());

            var fonts = (await host.Handlers["lyrics.fonts.get"](null))!.Value;
            Assert.AreEqual(JsonValueKind.String, fonts.GetProperty("families")[0].ValueKind);
            Assert.AreEqual(JsonValueKind.Number, fonts.GetProperty("weights")[0].GetProperty("weight").ValueKind);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AssertTexts(Assembly assembly, string name, Func<string, string> get)
    {
        using var file = assembly.GetManifestResourceStream(name)!;
        var texts = XDocument.Load(file).Descendants("data").ToArray();
        Assert.IsTrue(texts.Length > 40);
        foreach (var text in texts) Assert.AreEqual(text.Element("value")!.Value, get(text.Attribute("name")!.Value));
        Assert.AreEqual("NoSuchText", get("NoSuchText"));
    }

    private sealed class Host(string dataFolder) : IExtensionHost
    {
        public Dictionary<string, Func<JsonElement?, Task<JsonElement?>>> Handlers { get; } = [];

        public string DataFolder => dataFolder;

        public Task<JsonElement?> Request(string name, JsonElement? payload = null)
        {
            var request = payload!.Value;
            var body = Encoding.UTF8.GetBytes(request.GetProperty("body").GetString()!);
            var answer = RiseCall.Invoke(request.GetProperty("method").GetString()!, RiseArguments.Of(request.GetProperty("args")), body, CoreJson.Default.JsonElement);
            return Task.FromResult<JsonElement?>(answer.ValueKind == JsonValueKind.Null ? null : answer);
        }

        public void Handle(string name, Func<JsonElement?, Task<JsonElement?>> handler) => Handlers[name] = handler;
        public void Subscribe(string name, Action<JsonElement?> callback) { }
        public void Raise(string name, JsonElement? payload = null) => throw new NotSupportedException();
        public void AttachView(string slot, object content) => throw new NotSupportedException();
        public object? Take(string name) => name switch
        {
            "core.now" => new Func<string, JsonElement, string, JsonElement?>((method, args, body) =>
                RiseCall.Invoke(method, RiseArguments.Of(args), Encoding.UTF8.GetBytes(body), CoreJson.Default.JsonElement)),
            "core.lyricsClock" => ValueTuple.Create<Action<double, bool>, Action<double>, Action<long[]>, Func<double, (double, int, bool)>>(
                (_, _) => { }, _ => { }, _ => { }, _ => default),
            _ => null,
        };
        public void AddMenuItem(ExtensionMenuItem item) => throw new NotSupportedException();
    }
}
