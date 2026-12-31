using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

// Converting itself is tested in rise-player-core/rise-mpv.
[TestClass]
public sealed class RiseConverterTests
{
    [TestMethod]
    public async Task AConversionThatCannotStartSaysSo()
    {
        var folder = Path.GetTempPath();
        var destination = Path.Combine(folder, "rise no such.mp3");
        RiseConverter.Stop("not being converted");
        await Assert.ThrowsExactlyAsync<RiseCoreException>(() => RiseConverter.ConvertAsync(
            Path.Combine(folder, "no such mpv"), $$"""{"sourcePath":"a.flac","destinationPath":{{System.Text.Json.JsonSerializer.Serialize(destination)}}}""", _ => { }));
        Assert.IsFalse(File.Exists(destination));
        await Assert.ThrowsExactlyAsync<RiseCoreException>(() => RiseConverter.ConvertAsync("", "no json", _ => { }));
    }
}
