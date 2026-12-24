using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AudioCdTests
{
    [TestMethod]
    public void Toc_ParsesTracksAndDerivesSectorCounts()
    {
        // MusicBrainz disc ID calculation example: six audio tracks, one disc.
        var data = BuildToc((1, 2, 0, false), (2, 2, 15213, false), (3, 2, 32164, false), (4, 2, 46442, false),
            (5, 2, 63264, false), (6, 2, 80339, false), (0xAA, 2, 95312, false));

        var toc = CdToc.TryParse(data);

        Assert.IsNotNull(toc);
        Assert.AreEqual(6, toc.Tracks.Count);
        Assert.IsFalse(toc.Tracks.Any(track => !track.IsAudio));
        Assert.AreEqual(15213, toc.Tracks[0].SectorCount);
        Assert.AreEqual(14973, toc.Tracks[^1].SectorCount);
        Assert.AreEqual(TimeSpan.FromSeconds(15213 / 75d), toc.Tracks[0].Duration);
    }

    [TestMethod]
    public void Toc_MarksDataTracksAndSkipsThemFromDurationEnd()
    {
        var data = BuildToc((1, 2, 0, false), (2, 2, 7500, false), (3, 6, 15000, true), (0xAA, 6, 22500, true));

        var toc = CdToc.TryParse(data);

        Assert.IsNotNull(toc);
        Assert.AreEqual(3, toc.Tracks.Count);
        Assert.IsTrue(toc.Tracks[0].IsAudio);
        Assert.IsTrue(toc.Tracks[1].IsAudio);
        Assert.IsFalse(toc.Tracks[2].IsAudio);
        Assert.AreEqual(7500, toc.Tracks[1].SectorCount);
        Assert.AreEqual(7500, toc.Tracks[2].SectorCount);
    }

    [TestMethod]
    public void Toc_RejectsInvalidData()
    {
        Assert.IsNull(CdToc.TryParse(ReadOnlySpan<byte>.Empty));
        Assert.IsNull(CdToc.TryParse(new byte[4]));
        Assert.IsNull(CdToc.TryParse(BuildToc((1, 2, 0, false))));
    }

    [TestMethod]
    public void DiscId_MatchesMusicBrainzExample()
    {
        var toc = CdToc.TryParse(BuildToc((1, 2, 0, false), (2, 2, 15213, false), (3, 2, 32164, false), (4, 2, 46442, false),
            (5, 2, 63264, false), (6, 2, 80339, false), (0xAA, 2, 95312, false)))!;

        Assert.AreEqual("49HHV7Eb8UKF3aQiNmu1GR8vKTY-", CdDiscId.Compute(toc));
    }

    [TestMethod]
    public void CdText_ParsesDiscAndTrackFieldsAcrossPacks()
    {
        var packs = new List<byte>();
        AddPack(packs, 0x80, 0, 0, 0, "Test Album");
        AddPack(packs, 0x81, 0, 1, 0, "Test Artist");
        AddPack(packs, 0x80, 1, 2, 0, "A Very Long ");
        AddPack(packs, 0x80, 1, 3, 0, "Track Title");
        AddPack(packs, 0x81, 1, 4, 0, "Guest Singer");
        AddPack(packs, 0x80, 2, 5, 0, "Second");
        AddPack(packs, 0x87, 0, 6, 0, "ignored");

        var info = CdTextParser.Parse(packs.ToArray());

        Assert.AreEqual("Test Album", info.Title);
        Assert.AreEqual("Test Artist", info.Artist);
        Assert.AreEqual(2, info.Tracks.Count);
        Assert.AreEqual("A Very Long Track Title", info.Tracks[1].Title);
        Assert.AreEqual("Guest Singer", info.Tracks[1].Artist);
        Assert.AreEqual("Second", info.Tracks[2].Title);
    }

    [TestMethod]
    public void CdText_DecodesUnicodePacks()
    {
        var packs = new List<byte>();
        AddPack(packs, 0x80, 0, 0, 0, "Björk", wide: true);

        var info = CdTextParser.Parse(packs.ToArray());

        Assert.AreEqual("Björk", info.Title);
    }

    [TestMethod]
    public void CdText_SkipsEmptyAndUnknownInput()
    {
        Assert.AreEqual(CdTextInfo.Empty, CdTextParser.Parse(ReadOnlySpan<byte>.Empty));
        Assert.AreEqual(CdTextInfo.Empty, CdTextParser.Parse(new byte[18]));
    }

    private static byte[] BuildToc(params (int Track, int Control, int Lba, bool Data)[] tracks)
    {
        var descriptors = tracks.Length;
        var total = 4 + descriptors * 8;
        var data = new byte[total];
        var length = total - 2;
        data[0] = (byte)(length >> 8);
        data[1] = (byte)length;
        data[2] = 1;
        data[3] = (byte)tracks.Count(track => track.Track != 0xAA);

        for (var i = 0; i < descriptors; i++)
        {
            var (number, control, lba, dataTrack) = tracks[i];
            var offset = 4 + i * 8;
            data[offset + 1] = (byte)(0x10 | (dataTrack ? 0x04 : 0x00));
            data[offset + 2] = (byte)number;
            data[offset + 4] = (byte)(lba >> 24);
            data[offset + 5] = (byte)(lba >> 16);
            data[offset + 6] = (byte)(lba >> 8);
            data[offset + 7] = (byte)lba;
        }
        return data;
    }

    private static void AddPack(List<byte> packs, byte type, int track, int sequence, int block, string text, bool wide = false)
    {
        var payload = new byte[12];
        if (wide)
        {
            for (var i = 0; i < text.Length && i * 2 + 1 < payload.Length; i++)
            {
                payload[i * 2] = (byte)(text[i] >> 8);
                payload[i * 2 + 1] = (byte)text[i];
            }
        }
        else
        {
            var bytes = Encoding.Latin1.GetBytes(text);
            Array.Copy(bytes, payload, Math.Min(bytes.Length, payload.Length));
        }

        packs.Add(type);
        packs.Add((byte)track);
        packs.Add((byte)sequence);
        packs.Add((byte)((block << 4) | (wide ? 0x80 : 0)));
        packs.AddRange(payload);
        packs.AddRange(new byte[2]);
    }
}
