using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

/// <summary>The boundary between the app and the shared core, whatever is called across it.</summary>
[TestClass]
public sealed class CoreCallTests
{
    [TestMethod]
    public void Arguments_WithBrokenOrEmbeddedCharactersAreStillAccepted()
    {
        // File names on Windows can hold half of a surrogate pair, and tags can hold NULs.
        Assert.AreEqual("a\uFFFDb", AlbumEditions.BaseTitle("a\uD83Cb"));
        Assert.AreEqual("a\0b", AlbumEditions.BaseTitle("a\0b"));
    }

    [TestMethod]
    public void UnknownMethod_IsAMistakeInTheApp()
    {
        var error = Assert.ThrowsExactly<RiseCoreException>(() => RiseCall.Invoke("no.such", null, "", CoreJson.Default.String));
        Assert.AreEqual(RiseStatus.InvalidArgument, error.Status);
    }

    // Extensions are updated apart from the player, so what an installed one asks for has to stay.
    [TestMethod]
    public void AnOlderVisualiser_StillGetsTheColoursOfACover()
    {
        using var args = JsonDocument.Parse("""{"pixels":[0,0,200,255,0,0,200,255],"width":2,"height":1}""");
        var colours = RiseCall.Invoke("extensions.call", CoreCall.With("method", "visualiser.picturePalette").Add("args", args.RootElement, CoreJson.Default.JsonElement),
            [], CoreJson.Default.JsonElement);
        Assert.AreEqual(0xC80000, colours[0].GetInt32());
    }

    // One that is left out compiles, and fails only once the core gives it.
    [TestMethod]
    public void EveryEnumThatCrosses_CrossesByName()
    {
        var contexts = new[] { typeof(CoreJson).Assembly, typeof(RiseCall).Assembly }.SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsSubclassOf(typeof(JsonSerializerContext)));
        var missing = new List<string>();
        foreach (var context in contexts)
        {
            var options = ((JsonSerializerContext)context.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!).Options;
            var seen = new HashSet<Type>();
            var next = new Queue<Type>(context.GetCustomAttributesData().Where(data => data.AttributeType == typeof(JsonSerializableAttribute))
                .Select(data => (Type)data.ConstructorArguments[0].Value!));
            while (next.TryDequeue(out var type))
            {
                if (!seen.Add(type)) continue;
                if (type.IsEnum && !options.Converters.Any(converter => converter.CanConvert(type))
                    && type.GetCustomAttribute<JsonConverterAttribute>() is null) missing.Add($"{context.Name}: {type.Name}");
                if (type.HasElementType) next.Enqueue(type.GetElementType()!);
                foreach (var part in type.GetGenericArguments()) next.Enqueue(part);
                if (type.Namespace?.StartsWith("Rise", StringComparison.Ordinal) != true) continue;
                foreach (var property in type.GetProperties().Where(property => property.GetCustomAttribute<JsonIgnoreAttribute>() is null))
                    next.Enqueue(property.PropertyType);
            }
        }
        Assert.AreEqual("", string.Join(", ", missing));
    }

    [TestMethod]
    public void WholeLibrary_CrossesInOneQuickCall()
    {
        var songs = Enumerable.Range(0, 20_000).Select(i => new FoundDto($"Song {i}", $"Band {i / 10}", "")).ToArray();
        var watch = Stopwatch.StartNew();
        var others = CoreCall.Ask("albums.notOwned", CoreCall.With("kind", "songs")
            .Add("found", songs, CoreJson.Default.FoundDtoArray)
            .Add("owned", songs[1..], CoreJson.Default.FoundDtoArray), CoreJson.Default.Int32Array);
        Console.WriteLine($"Compared 20,000 songs in {watch.ElapsedMilliseconds} ms");
        CollectionAssert.AreEqual(new[] { 0 }, others);
        // Far above what it takes, to catch a call for each song rather than to measure.
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public void WhatAPathIs_IsQuickToAsk()
    {
        const int Count = 100_000;
        foreach (var path in new[] { @"C:\Music\Band\Album\01 Song.flac", "https://music.youtube.com/watch?v=1" })
        {
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < Count; i++) Assert.IsTrue(RiseMedia.SourceOf(path).IsSupported);
            Console.WriteLine($"{path}: {watch.Elapsed.TotalNanoseconds / Count:0} ns");
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public void Source_SaysWhatAPathIs()
    {
        var video = RiseMedia.SourceOf("https://music.youtube.com/watch?v=1");
        Assert.IsTrue(video is { IsStream: true, IsYouTube: true, IsYouTubeMusic: true, IsSupported: true, IsDisc: false, IsMidi: false });
        Assert.IsTrue(RiseMedia.SourceOf("applemusic://song/1") is { IsAppleMusic: true, IsStream: false, IsSpotify: false });
        Assert.IsTrue(RiseMedia.SourceOf("cdda://?device=E:&track=2") is { IsDisc: true, IsStream: false });
        Assert.IsTrue(RiseMedia.SourceOf(@"C:\a.mid") is { IsMidi: true, IsSupported: true });
        Assert.IsFalse(RiseMedia.SourceOf(@"C:\a.docx").IsSupported);
        Assert.AreEqual(3u, RiseMedia.SourceOf("dvd://?device=E:").Actions);
    }

    [TestMethod]
    public void DiscAddress_ReadsWhatItWrites()
    {
        Assert.AreEqual("cdda://?device=E:&track=3", DiscAddress.Of("cdda", @"e:\", 3));
        Assert.AreEqual(new DiscAddress("cdda://", "E:", 3), DiscAddress.Read("cdda://?device=E:&track=3"));
        Assert.AreEqual(new DiscAddress("dvd://", "D:", null), DiscAddress.Read(DiscAddress.Of("dvd", @"\\.\D:")));
        Assert.IsNull(DiscAddress.DriveName("Music"));
    }

    [TestMethod]
    public void StreamAddress_SaysWhatIsWrong()
    {
        static StreamAddressDto Check(string address) =>
            CoreCall.Ask("media.validateStream", CoreCall.With("address", address), CoreJson.Default.StreamAddressDto)!;
        Assert.AreEqual(new StreamAddressDto("https://example.com/a.mp3", null), Check(" https://example.com/a.mp3 "));
        Assert.AreEqual("hasCredentials", Check("https://me:secret@example.com/a").Problem);
        Assert.AreEqual("notAnAddress", Check("a.mp3").Problem);
    }

    [TestMethod]
    public void Biography_KeepsItsLook()
    {
        var parts = CoreCall.Ask("artists.biography", CoreCall.With("html", "A <b>bold</b><br>B"), CoreJson.Default.StyledTextArray)!;
        CollectionAssert.AreEqual(new StyledText[] { new("A ", false, false, false), new("bold", true, false, false), new("", false, false, true), new("B", false, false, false) }, parts);
    }

    [TestMethod]
    public void Equaliser_IsSharedThroughItsFile()
    {
        var file = Path.Combine(Path.GetTempPath(), $"rise-equaliser-{Guid.NewGuid():N}.json");
        try
        {
            Assert.AreEqual(new Equaliser("Flat", "", 0), Equaliser.Read(file));
            var chosen = Equaliser.Choose(file, "Vocal");
            StringAssert.StartsWith(chosen.Filter, "lavfi=[equalizer=f=62:width_type=o:width=1.2:g=-4,");
            // The equaliser app compares it with its own.
            Assert.IsTrue(Math.Abs(DateTime.UtcNow.Ticks - chosen.Revision) < TimeSpan.TicksPerMinute);
            Assert.AreEqual(chosen, Equaliser.Read(file));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
