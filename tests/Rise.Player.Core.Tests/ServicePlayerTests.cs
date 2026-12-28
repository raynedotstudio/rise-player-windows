using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

/// <summary>
/// The boundary between the app's web views and the players the shared core drives in them. When a player is opened,
/// reloaded and closed has its own tests, beside it.
/// </summary>
[TestClass]
public sealed class ServicePlayerTests
{
    private const string Song = "applemusic://song/1440";
    private const string Page = "https://music.apple.com/robots.txt";

    private sealed class SilentShell : IRiseClientShell
    {
        public Task<RiseResponse> SendAsync(RiseRequest request, CancellationToken cancellationToken) => Task.FromResult(new RiseResponse(0, []));
        public byte[] Protect(ReadOnlySpan<byte> plain) => plain.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> secret) => secret.ToArray();
        public void Log(string line) { }
    }

    private sealed class FakeView : IServiceWebView
    {
        public ConcurrentQueue<string> Orders { get; } = new();
        public Exception? Broken { get; init; }
        public Action<string>? Ran { get; set; }

        public Task StartAsync(string url, string script) => Broken is null ? Note($"start {url} {script.Contains("__riseAppleMusic")}") : Task.FromException(Broken);
        public Task GoAsync(string url) => Note($"go {url}");
        public Task CloseAsync() => Note("close");

        public Task RunAsync(string script, bool startsItem)
        {
            var call = script[(script.LastIndexOf("__riseAppleMusic.", StringComparison.Ordinal) + 17)..];
            if (startsItem) _ = Task.Run(() => Ran?.Invoke(call));
            return Note($"{call}{(startsItem ? " starts" : "")}");
        }

        private async Task Note(string order)
        {
            Orders.Enqueue(order);
            await Task.Yield();
        }
    }

    private readonly string folder = Path.Combine(Path.GetTempPath(), "rise-player-" + Guid.NewGuid().ToString("N"));
    private StreamingClient client = null!;

    [TestInitialize]
    public void SetUp()
    {
        client = new StreamingClient(folder, Path.Combine(folder, "cache"), new SilentShell());
        client.SignIn(new StreamingSession(StreamingProvider.AppleMusic, "dev", "us\"er", "gb"));
    }

    [TestCleanup]
    public void CleanUp()
    {
        client.Dispose();
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public async Task Song_IsOpenedPlayedAndStopped()
    {
        var view = new FakeView();
        using var player = client.OpenPlayer(StreamingProvider.AppleMusic, view);
        using var other = client.OpenPlayer(StreamingProvider.Spotify, new FakeView { Broken = new InvalidOperationException("Not mine.") });
        view.Ran = _ =>
        {
            player.PageSaid(Page, """{"type":"loaded","requestId":"1","title":"Söng","artist":"Band","album":"Record","catalogDurationMs":200000}""");
            player.PageSaid(Page, """{"type":"state","playing":true,"positionMs":5000,"durationMs":200000}""");
        };
        var opening = player.OpenAsync(Song);
        await Until(() => !view.Orders.IsEmpty);
        player.PageLoaded(Page);
        player.PageSaid(Page, """{"type":"ready","authorized":true}""");
        Assert.AreEqual(new ServicePlayerOpened("Söng", "Band", "Record", null, ""), await opening.WaitAsync(TimeSpan.FromSeconds(10)));
        CollectionAssert.AreEqual(new[]
        {
            $"start {Page} True", "configure(\"dev\", \"us\\\"er\", \"gb\", \"1440\");", "setVolume(1);", "setCrossfade(0);", "setSmartVolume(false);", "load(\"1\", 'song', \"1440\"); starts",
        }, view.Orders.ToArray());
        await Until(() => player.State.PositionMs >= 5000);
        Assert.IsTrue(player.State is { IsPlaying: true, HasMedia: true, IsStation: false, DurationMs: 200_000 });
        Assert.IsNull(player.StationSong);
        Assert.IsFalse(other.State.HasMedia);

        view.Orders.Clear();
        var (completed, stopped) = (0, new ConcurrentQueue<ServicePlayerStop>());
        player.Completed += (_, _) => completed++;
        player.Stopped += (_, stop) => stopped.Enqueue(stop);
        player.Toggle();
        player.Seek(61_500);
        player.SetVolume(50, isMuted: false);
        player.SetCrossfade(3);
        player.SetSmartVolume(true);
        player.PageSaid(Page, """{"type":"error","message":"gone"}""");
        player.PageSaid(Page, """{"type":"ended"}""");
        player.Stop();
        CollectionAssert.AreEqual(new[] { "pause();", "seek(61.500);", "setVolume(0.125);", "setCrossfade(3);", "setSmartVolume(true);", "stop();" }, view.Orders.ToArray());
        Assert.AreEqual(1, completed);
        Assert.AreEqual(new ServicePlayerStop(false, "gone"), stopped.Single());
        Assert.IsFalse(player.State.HasMedia);
    }

    [TestMethod]
    public async Task Station_NamesItsSongs()
    {
        const string station = "applemusic://station/ra.1";
        var view = new FakeView();
        using var player = client.OpenPlayer(StreamingProvider.AppleMusic, view);
        view.Ran = _ => player.PageSaid(Page, """{"type":"loaded","requestId":"1","title":"One","artist":"A","album":"B","catalogDurationMs":1000}""");
        var opening = player.OpenAsync(station);
        await Until(() => !view.Orders.IsEmpty);
        player.PageSaid(Page, """{"type":"ready","authorized":true}""");
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(new StationSong(station, "One", "A", "B", null), player.StationSong);

        StationSong? next = null;
        player.StationSongChanged += (_, song) => next = song;
        player.PageSaid(Page, """{"type":"nowPlaying","title":"Two","artist":"A","album":"B","artworkUrl":"https://a/2.jpg","catalogDurationMs":1000}""");
        Assert.AreEqual(new StationSong(station, "Two", "A", "B", "https://a/2.jpg"), next);
        Assert.IsTrue(player.State.IsStation);
    }

    [TestMethod]
    public async Task ViewThatCannotOpen_SaysWhy()
    {
        using var player = client.OpenPlayer(StreamingProvider.AppleMusic, new FakeView { Broken = new InvalidOperationException("No rüntime.") });
        var opened = await player.OpenAsync(Song).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(new ServicePlayerOpened("", "", "", ServicePlayerProblem.NoView, "No rüntime."), opened);
        Assert.AreEqual(ServicePlayerProblem.NotSupported, (await player.OpenAsync("C:\\song.mp3")).Problem);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.IsTrue(done());
    }
}
