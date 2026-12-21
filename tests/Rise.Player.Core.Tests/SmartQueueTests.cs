using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SmartQueueTests
{
    private static readonly SongTraits Seed = new(@"C:\m\seed.mp3", "Seed", "Band", "First", "Indie; Rock", 2010);

    [TestMethod]
    public void Pick_PrefersSameArtistGenreAndEra()
    {
        var library = new[]
        {
            new SongTraits(@"C:\m\jazz.mp3", "Smooth", "Trio", Genre: "Jazz", Year: 1960),
            new SongTraits(@"C:\m\band.mp3", "Second", "Band", Genre: "Rock", Year: 2012),
            new SongTraits(@"C:\m\rock.mp3", "Loud", "Other Band", Genre: "Rock", Year: 2011),
        };
        var picks = SmartQueuePicker.Pick(Seed, library, new HashSet<string>(), 2, new Random(1));
        CollectionAssert.AreEqual(new[] { @"C:\m\band.mp3", @"C:\m\rock.mp3" }, picks.Select(p => p.Path).ToArray());
    }

    [TestMethod]
    public void Pick_SkipsExcludedSongsAndTheSeed()
    {
        var library = new[]
        {
            Seed,
            new SongTraits(@"C:\m\copy.flac", "seed", "BAND"),
            new SongTraits(@"C:\m\queued.mp3", "Queued", "Band"),
            new SongTraits(@"C:\m\streamed-twin.mp3", "Twin", "Band"),
            new SongTraits(@"C:\m\free.mp3", "Free", "Band"),
        };
        var exclude = new HashSet<string> { @"C:\m\queued.mp3", new SongTraits("x", "Twin", "Band").SongKey };
        var picks = SmartQueuePicker.Pick(Seed, library, exclude, 5, new Random(1));
        CollectionAssert.AreEqual(new[] { @"C:\m\free.mp3" }, picks.Select(p => p.Path).ToArray());
    }

    [TestMethod]
    public void Pick_KeepsVarietyBetweenArtists()
    {
        var library = Enumerable.Range(0, 6).Select(i => new SongTraits($@"C:\m\band{i}.mp3", $"Song {i}", "Band", Genre: "Rock"))
            .Append(new SongTraits(@"C:\m\other.mp3", "Other", "Someone", Genre: "Rock"))
            .ToArray();
        var picks = SmartQueuePicker.Pick(Seed, library, new HashSet<string>(), 3, new Random(1));
        Assert.AreEqual(3, picks.Count);
        Assert.AreEqual(2, picks.Count(p => p.Artist == "Band"));
        Assert.IsTrue(picks.Any(p => p.Artist == "Someone"));
    }

    [TestMethod]
    public void Pick_FallsBackToAnySongWhenNothingIsAlike()
    {
        var library = new[] { new SongTraits(@"C:\m\x.mp3", "X", "Nobody", Genre: "Polka") };
        var picks = SmartQueuePicker.Pick(Seed, library, new HashSet<string>(), 3, new Random(1));
        Assert.AreEqual(1, picks.Count);
    }

    [TestMethod]
    public void SpotifyRadio_ReadsTrackIdsInOrderWithoutSeed()
    {
        const string seed = "4uLU6hMCjMI75M1A2tKUQC";
        const string json = """
            {"tracks":[{"uri":"spotify:track:4uLU6hMCjMI75M1A2tKUQC"},{"uri":"spotify:track:1111111111111111111111"},
             {"original_gid":"x","uri":"spotify:track:2222222222222222222222"},{"uri":"spotify:track:1111111111111111111111"},
             {"uri":"spotify:album:3333333333333333333333"}]}
            """;
        CollectionAssert.AreEqual(new[] { "1111111111111111111111", "2222222222222222222222" },
            SpotifyRecommendationParser.TrackIds(json, seed).ToArray());
    }

    [TestMethod]
    public void SpotifySearch_FindsTrackByTitleAndArtist()
    {
        const string json = """
            {"data":{"searchV2":{"tracksV2":{"items":[
              {"item":{"data":{"uri":"spotify:track:1111111111111111111111","name":"Song (Live)","artists":{"items":[{"profile":{"name":"Band"}}]}}}},
              {"item":{"data":{"uri":"spotify:track:2222222222222222222222","name":"Song","artists":{"items":[{"profile":{"name":"Band"}}]}}}}
            ]}}}}
            """;
        Assert.AreEqual("2222222222222222222222", SpotifyRecommendationParser.FindTrackId(json, "Song", "Band"));
        Assert.IsNull(SpotifyRecommendationParser.FindTrackId(json, "Song", "Nobody"));
    }

    [TestMethod]
    public void AppleResourceIds_ReadsNumericIds()
    {
        const string json = """{"data":[{"id":"123","type":"artists"},{"id":"r.abc","type":"artists"},{"id":"456","type":"artists"}]}""";
        CollectionAssert.AreEqual(new[] { "123", "456" }, AppleMusicApiParser.ParseResourceIds(json).ToArray());
    }
}
