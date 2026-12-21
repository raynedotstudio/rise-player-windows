using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SpotifyCanvasTests
{
    private const string TrackUri = "spotify:track:4uLU6hMCjMI75M1A2tKUQC";
    private const string VideoUrl = "https://canvaz.scdn.co/upload/artist/abc/video/def.cnvs.mp4";

    [TestMethod]
    public void Request_NamesEachTrack()
    {
        var request = SpotifyCanvasProtocol.EncodeRequest(new[] { TrackUri });
        var uri = Encoding.UTF8.GetBytes(TrackUri);
        var expected = new List<byte> { 0x0A, (byte)(uri.Length + 2), 0x0A, (byte)uri.Length };
        expected.AddRange(uri);
        CollectionAssert.AreEqual(expected.ToArray(), request);
    }

    [TestMethod]
    public void Response_ReadsVideoCanvases()
    {
        var response = Response(
            Canvas(id: "a", url: VideoUrl, type: 2, trackUri: TrackUri),
            Canvas(id: "b", url: "https://i.scdn.co/image/still.jpg", type: 0, trackUri: "spotify:track:0000000000000000000000"));
        var videos = SpotifyCanvasProtocol.ParseResponse(response);
        Assert.AreEqual(1, videos.Count);
        Assert.AreEqual(TrackUri, videos[0].TrackUri);
        Assert.AreEqual(VideoUrl, videos[0].Url);
    }

    [TestMethod]
    public void Response_SkipsUnknownFieldsAndSurvivesDamage()
    {
        var canvas = Canvas(id: "a", url: VideoUrl, type: 1, trackUri: TrackUri, extraFixed: true);
        var whole = Response(canvas);
        Assert.AreEqual(1, SpotifyCanvasProtocol.ParseResponse(whole).Count);
        Assert.AreEqual(0, SpotifyCanvasProtocol.ParseResponse(whole[..^6]).Count);
        Assert.AreEqual(0, SpotifyCanvasProtocol.ParseResponse(new byte[] { 0xFF }).Count);
    }

    [TestMethod]
    public void Search_FindsAlbumByTitleAndArtist()
    {
        const string json = """
            {"data":{"searchV2":{"albumsV2":{"items":[
              {"data":{"uri":"spotify:album:111","name":"Other","artists":{"items":[{"profile":{"name":"Band"}}]}}},
              {"data":{"uri":"spotify:album:222","name":"The Album (Deluxe)","artists":{"items":[{"profile":{"name":"Band"}}]}}},
              {"data":{"uri":"spotify:album:333","name":"the album","artists":{"items":[{"profile":{"name":"Band"}}]}}}
            ]}}}}
            """;
        Assert.AreEqual("333", SpotifySearchParser.FindAlbumId(json, "The Album", "Band"));
        Assert.IsNull(SpotifySearchParser.FindAlbumId(json, "The Album", "Someone Else"));
    }

    [TestMethod]
    public void Search_ReadsUnwrappedItems()
    {
        const string json = """{"data":{"searchV2":{"albumsV2":{"items":[{"uri":"spotify:album:444","name":"Album","artists":{"items":[{"profile":{"name":"Band, Friend"}}]}}]}}}}""";
        Assert.AreEqual("444", SpotifySearchParser.FindAlbumId(json, "Album", "Band"));
        Assert.IsNull(SpotifySearchParser.FindAlbumId("not json", "Album", "Band"));
    }

    [TestMethod]
    public void Plan_FromProductString()
    {
        Assert.AreEqual(SpotifyPlan.Premium, SpotifyAccountParser.PlanFromProduct("PREMIUM"));
        Assert.AreEqual(SpotifyPlan.Free, SpotifyAccountParser.PlanFromProduct("FREE"));
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.PlanFromProduct(""));
        Assert.AreEqual(SpotifyPlan.Premium, SpotifyAccountParser.ParseProductState("""{"catalogue":"premium","type":"premium"}"""));
        Assert.AreEqual(SpotifyPlan.Free, SpotifyAccountParser.ParseProductState("""{"type":"free"}"""));
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.ParseProductState("""{"other":1}"""));
    }

    private static byte[] Response(params byte[][] canvases)
    {
        var stream = new MemoryStream();
        foreach (var canvas in canvases) Field(stream, 1, canvas);
        stream.Write(new byte[] { 0x10, 0x90, 0x1C }); // ttl_in_seconds = 3600
        return stream.ToArray();
    }

    private static byte[] Canvas(string id, string url, int type, string trackUri, bool extraFixed = false)
    {
        var stream = new MemoryStream();
        Field(stream, 1, Encoding.UTF8.GetBytes(id));
        Field(stream, 2, Encoding.UTF8.GetBytes(url));
        stream.Write(new byte[] { 0x20, (byte)type });
        Field(stream, 5, Encoding.UTF8.GetBytes(trackUri));
        if (extraFixed) stream.Write(new byte[] { 0x3D, 1, 2, 3, 4 }); // field 7, fixed32
        return stream.ToArray();
    }

    private static void Field(Stream stream, int field, byte[] value)
    {
        stream.WriteByte((byte)(field << 3 | 2));
        stream.WriteByte((byte)value.Length);
        stream.Write(value);
    }
}
