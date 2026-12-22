using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class HlsVariantPickerTests
{
    private static readonly Uri Master = new("https://example.com/art/master.m3u8");

    private static string? Pick(params (string Codec, string Size, int Bandwidth)[] streams) =>
        HlsVariantPicker.PickForArtwork("#EXTM3U\n" + string.Concat(streams.Select(stream =>
            $"#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH={stream.Bandwidth},CODECS=\"{stream.Codec}\",RESOLUTION={stream.Size}\r\n{stream.Codec}-{stream.Size}-{stream.Bandwidth}.m3u8\r\n")),
            Master)?.Segments.Last();

    [TestMethod]
    public void PicksTheSmallestStreamThatIsLargeEnough() =>
        Assert.AreEqual("avc1-768x768-3.m3u8", Pick(("avc1", "3840x3840", 9), ("avc1", "768x768", 3), ("avc1", "486x486", 1), ("avc1", "1080x1080", 5)));

    [TestMethod]
    public void PicksTheLargestWhenAllAreSmall() =>
        Assert.AreEqual("avc1-486x486-2.m3u8", Pick(("avc1", "270x270", 1), ("avc1", "486x486", 2)));

    [TestMethod]
    public void PrefersH264() =>
        Assert.AreEqual("avc1-1080x1080-5.m3u8", Pick(("hvc1", "768x768", 3), ("avc1", "1080x1080", 5)));

    [TestMethod]
    public void PicksTheBestBitrateAtOneSize() =>
        Assert.AreEqual("avc1-768x768-6.m3u8", Pick(("avc1", "768x768", 3), ("avc1", "768x768", 6)));

    [TestMethod]
    public void ReturnsNullWithoutStreams() => Assert.IsNull(HlsVariantPicker.PickForArtwork("#EXTM3U", Master));
}
