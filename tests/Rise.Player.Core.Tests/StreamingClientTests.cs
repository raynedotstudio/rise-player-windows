using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

/// <summary>
/// The boundary between the app and the shared streaming client: that questions, requests, secrets and events cross it
/// whole. What the client asks and how it reads the answers has its own tests, beside it.
/// </summary>
[TestClass]
public sealed class StreamingClientTests
{
    private sealed class FakeShell : IRiseClientShell
    {
        public Func<RiseRequest, CancellationToken, Task<RiseResponse>> Answer { get; set; } = (_, _) => Json(500, "");
        public ConcurrentQueue<RiseRequest> Requests { get; } = new();
        public ConcurrentQueue<string> Lines { get; } = new();

        public Task<RiseResponse> SendAsync(RiseRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return Answer(request, cancellationToken);
        }

        // Enough to see that what is kept went through here.
        public byte[] Protect(ReadOnlySpan<byte> plain) => Flip(plain);
        public byte[] Unprotect(ReadOnlySpan<byte> secret) => Flip(secret);
        public void Log(string line) => Lines.Enqueue(line);

        private static byte[] Flip(ReadOnlySpan<byte> bytes)
        {
            var flipped = bytes.ToArray();
            for (var i = 0; i < flipped.Length; i++) flipped[i] ^= 0x5A;
            return flipped;
        }
    }

    private static readonly StreamingSession Apple = new(StreamingProvider.AppleMusic, "developer", "user – ü", "gb",
        new DateTimeOffset(2090, 1, 2, 3, 4, 5, 678, TimeSpan.Zero));

    private readonly string folder = Path.Combine(Path.GetTempPath(), "rise-client-" + Guid.NewGuid().ToString("N"));
    private readonly FakeShell shell = new();

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private static Task<RiseResponse> Json(int status, string body) => Task.FromResult(new RiseResponse(status, Encoding.UTF8.GetBytes(body)));

    [TestMethod]
    public void SignIn_IsKeptEncryptedForTheNextStart()
    {
        using (var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell))
        {
            var changes = new List<StreamingProvider>();
            client.SessionChanged += (_, provider) => changes.Add(provider);
            Assert.AreEqual(0, client.SignedInProviders.Count);
            Assert.IsNull(client.Session(StreamingProvider.AppleMusic));

            client.SignIn(Apple);
            client.Renew(Apple with { AccessToken = "newer" });

            CollectionAssert.AreEqual(new[] { StreamingProvider.AppleMusic }, changes);
        }
        var kept = File.ReadAllBytes(Path.Combine(folder, "streaming-sessions.bin"));
        Assert.IsFalse(Encoding.UTF8.GetString(kept).Contains("newer"));

        using (var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell))
        {
            Assert.AreEqual(Apple with { AccessToken = "newer" }, client.Session(StreamingProvider.AppleMusic));
            Assert.AreEqual(StreamingProvider.AppleMusic, client.SignedInProviders.Single());
            Assert.IsFalse(client.HasSignedIn(StreamingProvider.Spotify));
            client.SignOut(StreamingProvider.AppleMusic);
            Assert.AreEqual(0, client.SignedInProviders.Count);
        }
    }

    [TestMethod]
    public void SignIn_ToSeveralServicesPutsTheChosenOneFirst()
    {
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        client.SignIn(Apple);
        client.SignIn(Apple with { Provider = StreamingProvider.Spotify });

        client.PutFirst(StreamingProvider.Spotify);
        CollectionAssert.AreEqual(new[] { StreamingProvider.Spotify, StreamingProvider.AppleMusic }, client.SignedInProviders.ToArray());
        client.PutFirst(StreamingProvider.AppleMusic);
        CollectionAssert.AreEqual(new[] { StreamingProvider.AppleMusic, StreamingProvider.Spotify }, client.SignedInProviders.ToArray());
    }

    // The names and the numbers are what every released version wrote, so nobody has to sign in again.
    [TestMethod]
    public void SignIn_OfAnEarlierVersionStillCounts()
    {
        Directory.CreateDirectory(folder);
        const string saved = """{"Spotify":{"Provider":1,"AccessToken":"a","SecondaryToken":"c","Storefront":null,"ExpiresAt":"2090-01-02T03:04:05.6780000+00:00","IsExpired":false}}""";
        File.WriteAllBytes(Path.Combine(folder, "streaming-sessions.bin"), shell.Protect(Encoding.UTF8.GetBytes(saved)));

        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);

        Assert.AreEqual(new StreamingSession(StreamingProvider.Spotify, "a", "c", null, Apple.ExpiresAt), client.Session(StreamingProvider.Spotify));
    }

    [TestMethod]
    public async Task SignIn_ReadsWhatToDoNext()
    {
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        client.BeginSignIn(StreamingProvider.Spotify);

        var step = await client.LookAtSignInAsync(StreamingProvider.Spotify, new("https://accounts.spotify.com/en/login", null, []));

        Assert.AreEqual(StreamingSignInStep.StageName.Page, step.Stage);
    }

    [TestMethod]
    public async Task SongsOfAnItem_AreKnownForItsFiles()
    {
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        var file = new SongsEntry([@"C:\Music\a.mp3"], "Söng", "Band", "Record", null, TimeSpan.FromSeconds(2), IsVideo: false);

        var known = client.KnownSongs(library: null, file)!;
        Assert.AreEqual(new PlaylistSong(@"C:\Music\a.mp3", "Söng", "Band", "Record", null, 2000), known.Single());
        var found = await client.SongsOfAsync(library: null, file, all: true);
        CollectionAssert.AreEqual(known, found.Songs);
        Assert.IsNull(found.Problem);

        // What is behind a link is not known until its service was asked.
        var link = file with { Paths = ["https://music.apple.com/gb/album/record/1"] };
        Assert.IsNull(client.KnownSongs(library: null, link));
        shell.Answer = (_, _) => Json(404, "");
        found = await client.SongsOfAsync(library: null, link, all: true);
        Assert.AreEqual(0, found.Songs.Length);
        Assert.AreEqual("service", found.Problem!.Kind);
        Assert.AreEqual(link.Paths[0], found.Problem.Link);
        Assert.IsNotNull(found.Problem.Problem);
    }

    [TestMethod]
    public async Task Pictures_GiveTheirColours()
    {
        Directory.CreateDirectory(folder);
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        var none = new Uri(Path.Combine(folder, "none.png"));

        Assert.AreEqual(0x202020, await client.PictureColourAsync(none, forPage: true));
        Assert.IsNull(await client.PictureColourAsync(none, forPage: false));
        Assert.IsNull(await client.VideoStillAsync(Path.Combine(folder, "none.mp4"), folder));
        client.ForgetStills();
        shell.Answer = (_, _) => Json(404, "");
        Assert.IsNull(await client.ArtistHeroAsync("Nobody", null, null, 640));
        Assert.IsNull(await client.AlbumHeroAsync("Nothing", "Nobody", null, null, null));
        Assert.IsNull(await client.FirstMovingAlbumAsync([new("Nothing", "Nobody", IsVideo: false)], null, 640));
    }

    [TestMethod]
    public async Task Question_ReadsTheAnswerOfARequestTheShellMade()
    {
        shell.Answer = async (_, _) =>
        {
            await Task.Yield();
            return await Json(200, """{ "results": [ { "artistName": "Björk", "artistLinkUrl": "https://music.apple.com/us/artist/5" } ] }""");
        };
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);

        Assert.AreEqual("https://music.apple.com/us/artist/5", await client.ArtistUrlAsync("Björk"));
        var request = shell.Requests.Single();
        StringAssert.Contains(request.Url, "itunes.apple.com/search");
        Assert.IsNull(request.ContentType);
    }

    [TestMethod]
    public async Task ShellThatThrows_IsAServiceThatGaveNoAnswer()
    {
        shell.Answer = (_, _) => throw new IOException("no network");
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        Assert.IsNull(await client.ArtistUrlAsync("Band"));
        Assert.IsNull(await client.SearchAsync("nobody is signed in"));
    }

    private const string LibraryPage = """
        { "data": [
            { "id": "i.1", "type": "library-songs", "attributes": { "name": "Cloud Song", "artistName": "Sky Artist", "albumName": "Cloud Album", "genreNames": ["Pop"], "durationInMillis": 1000, "artwork": { "url": "https://a.example/1.jpg" } } },
            { "id": "i.2", "type": "library-songs", "attributes": { "name": "Rain Song", "artistName": "Sky Artist & Guest", "albumName": "Cloud Album", "genreNames": ["Pop"], "durationInMillis": 1000 } }
        ], "meta": { "total": 2 } }
        """;

    // A client whose fused library has been read.
    private async Task<StreamingClient> NewFusedClient()
    {
        shell.Answer = (request, _) => Json(200, request.Url.Contains("/library/songs") ? LibraryPage : "picture");
        var client = NewClient();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.LibraryStatusChanged += (_, _) => { if (client.LibraryStatus is { IsReading: false, SongCount: > 0 }) ready.TrySetResult(); };
        client.SignIn(Apple);
        client.FuseLibrary(isOn: true, folder);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return client;
    }

    [TestMethod]
    public async Task FusedLibrary_IsReadWithTheSignInAndLeavesWithIt()
    {
        using var client = await NewFusedClient();
        Assert.AreEqual(new StreamingLibraryStatus(StreamingProvider.AppleMusic, 2, IsReading: false, ReadFailed: false), client.LibraryStatus);
        Assert.AreEqual(StreamingProvider.AppleMusic, client.FusedProviders.Single());
        Assert.AreEqual(client.LibraryStatus, client.LibraryStatuses.Single());
        Assert.AreEqual("https://a.example/1.jpg", client.LibraryCover("applemusic://song/i.1"));
        var headers = shell.Requests.First().Headers.ToDictionary(pair => pair[0], pair => pair[1]);
        Assert.AreEqual("Bearer developer", headers["Authorization"]);
        Assert.AreEqual("user – ü", headers["Music-User-Token"]);

        var changes = 0;
        client.LibraryChanged += (_, _) => changes++;
        client.SignOut(StreamingProvider.AppleMusic);
        Assert.AreEqual(1, changes);
        Assert.AreEqual(0, client.FusedProviders.Count);
        Assert.IsNull(client.LibraryStatus.Provider);
    }

    [TestMethod]
    public async Task FusedLibrary_JoinsEverySectionOfTheCatalogue()
    {
        using var client = await NewFusedClient();
        using var indexer = new Rise.Library.LibraryIndexer(Path.Combine(folder, "library.db"), (string[])[".mp3"]);
        using (var local = indexer.OpenCatalog(Array.Empty<string>()))
            Assert.AreEqual(0, local.Entries(LibraryHubKind.Songs).Length);

        using (var visible = indexer.OpenCatalog((string[])["applemusic://song/i.2"], client.Core))
        {
            var album = visible.Entries(LibraryHubKind.Albums).Single();
            CollectionAssert.AreEqual(new[] { "applemusic://song/i.1" }, album.Paths);
            Assert.AreEqual("https://a.example/1.jpg", album.ArtworkUrl);
            Assert.AreEqual(LibraryHubKind.Songs, visible.Search("cloud song", LibrarySearchFilter.Songs, LibrarySortField.Title, descending: false).Single().Kind);
            Assert.AreEqual(1, visible.Entries(LibraryHubKind.Songs, scope: new HubScope(Source: HubSource.Streaming)).Length);
            Assert.AreEqual(0, visible.Entries(LibraryHubKind.Songs, scope: new HubScope(Source: HubSource.Local)).Length);
        }

        using var catalog = indexer.OpenCatalog(Array.Empty<string>(), client.Core);
        Assert.AreEqual("Cloud Album", catalog.FindAlbum((string[])["applemusic://song/i.1"], "", "")?.Title);
        Assert.AreEqual("Cloud Album", catalog.FindAlbum(Array.Empty<string>(), "cloud album", "Sky Artist")?.Title);
        Assert.IsNull(catalog.FindAlbum(Array.Empty<string>(), "Other", "Sky Artist"));
        Assert.AreEqual("Sky Artist", catalog.LeadArtist((string[])["applemusic://song/i.1"], "Sky Artist"));
        Assert.IsNull(catalog.LeadArtist((string[])["missing"], "Nobody"));
        using var settings = Rise.Library.Native.RiseSettings.Open(Path.Combine(folder, "taste.json"), out _);
        var rain = new NamedSong("applemusic://song/i.2", "Rain Song", "Sky Artist");
        var cloud = new NamedSong("applemusic://song/i.1", "Cloud Song", "Sky Artist");
        Task<string[]> More(RiseHubCatalog? library, params NamedSong[] queued) =>
            client.MoreSongsAsync(library, cloud, queued, settings.Taste([rain]), isOnline: false);
        Assert.AreEqual(0, (await More(null, cloud)).Length);
        Assert.AreEqual(0, (await More(catalog, cloud, rain)).Length);

        Assert.AreEqual(Suggest.Normally, settings.SaidOf([rain]));
        settings.SetSuggest([rain], Suggest.Never);
        Assert.AreEqual(Suggest.Never, settings.SaidOf([rain]));
        Assert.AreEqual(new HeldBack(0, 1), settings.HeldBack());
        Assert.AreEqual(0, (await More(catalog, cloud)).Length);
        settings.ClearSuggestions();
        Assert.AreEqual(new HeldBack(0, 0), settings.HeldBack());
        CollectionAssert.AreEqual(new[] { rain.Path }, await More(catalog, cloud));
        // It is not given a second time.
        Assert.AreEqual(0, (await More(catalog, cloud)).Length);

        var choices = catalog.FilterChoices(LibraryHubKind.Songs);
        var filter = new HubFilter { Among = [rain.Path], Decade = choices.Decades.FirstOrDefault() is var decade and not 0 ? decade : null };
        Assert.AreEqual("Rain Song", catalog.Entries(LibraryHubKind.Songs, scope: new HubScope(Filter: filter)).Single().Title);
        Assert.AreEqual(0, catalog.Entries(LibraryHubKind.Songs, scope: new HubScope(Filter: new HubFilter { Genre = "None such" })).Length);
    }

    [TestMethod]
    public void SearchPage_AsksOncePerSearch()
    {
        using var client = NewClient();
        using var page = client.OpenSearchPage();
        var first = page.Look("band", StreamingProvider.AppleMusic, SearchCategory.Songs);
        Assert.IsTrue(first is { IsNew: true, IsSearching: true, Ask.Category: SearchCategory.All });
        Assert.IsNull(page.Look("band", StreamingProvider.AppleMusic, SearchCategory.Songs).Ask);
        var further = page.Answered(first.Ask!, [SearchCategory.Songs]);
        Assert.AreEqual(SearchCategory.Songs, further?.Ask?.Category);
        Assert.IsFalse(page.Answered(further!.Ask!, null)!.IsSearching);
        Assert.IsTrue(page.Look("band", null, SearchCategory.All) is { IsNew: true, Ask: null });

        var sections = SearchPage.Sections(SearchCategory.All, [new(SearchCategory.Songs, 9)], [new(SearchCategory.Albums, 1)]);
        CollectionAssert.AreEqual(new SearchSectionPlan[] { new(SearchCategory.Songs, false, 4, true), new(SearchCategory.Albums, true, 1, false) }, sections);
        CollectionAssert.AreEqual(Array.Empty<string>(), CoreFiles.NewLibraryFolders([], ["", @"Z:\nowhere"]));
    }

    [TestMethod]
    public void SearchPage_PutsTheNearestNameAtTheTop()
    {
        Assert.IsNull(SearchPage.Top("band", []));
        Assert.AreEqual(1, SearchPage.Top("the band", [new(SearchCategory.Songs, false, "Song by the band"), new(SearchCategory.Artists, true, "The Band")]));
    }

    [TestMethod]
    public void Song_NamesAnItemBeforeItPlays()
    {
        using var client = NewClient();
        var song = client.Song(@"C:\nowhere\Lost song.mp3");
        Assert.AreEqual("Lost song.mp3", song.Title);
        Assert.IsTrue(song.NeedsReading);
        Assert.IsNull(client.CoverOf(song));
        Assert.IsNull(client.OpeningDetails(@"C:\nowhere\Lost song.mp3"));
        Assert.AreEqual("Lost song.mp3", client.ReadSong(@"C:\nowhere\Lost song.mp3").Title);
        client.ForgetSong(@"C:\nowhere\Lost song.mp3");

        client.SetTrackDetails("https://y/1", new RemoteTrackInfo("Song", "Band", "Album", "https://a.example/1.jpg") { Duration = TimeSpan.FromSeconds(200) });
        var opening = client.OpeningDetails("https://y/1")!;
        Assert.AreEqual(("Song", TimeSpan.FromSeconds(200), true), (opening.Title, opening.Duration, opening.IsStream));
        Assert.AreEqual("https://a.example/1.jpg", client.Song("https://y/1").ArtworkUrl);
        Assert.AreEqual("Band", client.NoteStationSong("https://y/1", new RemoteTrackInfo("Next", "", "", null)).Artist);
        Assert.AreEqual("Next", client.TrackDetails("https://y/1")?.Title);
    }

    [TestMethod]
    public async Task TrackDetails_NameASongAndShareItsPicture()
    {
        shell.Answer = (_, _) => Json(200, "picture");
        using var client = NewClient();
        Assert.IsNull(client.TrackDetails("https://y/1"));
        Assert.IsNull(await client.TrackArtworkAsync("https://y/1"));
        var details = new RemoteTrackInfo("Söng", "Band", "Album", "https://a.example/1.jpg") { IsVideoPreview = true, Duration = TimeSpan.FromSeconds(200) };
        client.SetTrackDetails("https://y/1", details);
        client.SetTrackDetails("https://y/2", details with { Title = "Other" });
        Assert.AreEqual(details, client.TrackDetails("https://y/1"));

        Assert.IsNull(client.ReadyArtwork("https://y/1"));
        var picture = await client.TrackArtworkAsync("https://y/1");
        Assert.AreEqual("picture", Encoding.UTF8.GetString(picture!));
        Assert.AreSame(picture, client.ReadyArtwork("https://y/2"));
        Assert.AreEqual(1, shell.Requests.Count);
        // What a page left out is empty.
        client.SetTrackDetails("https://y/3", new RemoteTrackInfo("Song", null!, null!, null));
        Assert.AreEqual("", client.TrackDetails("https://y/3")?.Artist);
        Assert.IsNull(client.ReadyArtwork("https://y/3"));
    }

    [TestMethod]
    public async Task RefusedSignIn_IsUnauthorized()
    {
        shell.Answer = (_, _) => Json(401, "");
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        client.SignIn(Apple);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => client.AskAsync("catalogSongId", JsonSerializer.SerializeToElement(new { libraryId = "i.1" })));
        var refused = await client.CollectionAsync("https://music.apple.com/library/playlist/p.abc");
        Assert.AreEqual(StreamingProblem.SessionExpired, refused.Problem);
        Assert.AreEqual(0, refused.Tracks.Length);
    }

    [TestMethod]
    public async Task FailedInstall_IsAnInvalidOperation()
    {
        shell.Answer = (_, _) => Json(404, "");
        using var client = NewClient();
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            client.InstallExtensionAsync(new ExtensionHostDto(folder), "https://e.example/a.rmpx"));
        Assert.AreEqual("The extension could not be downloaded.", failure.Message);
    }

    [TestMethod]
    public async Task WaitingForADisc_EndsWhenItIsCancelled()
    {
        using var client = NewClient();
        using var stop = new CancellationTokenSource();
        var waiting = InsertedDiscs.WaitAsync(client, isVideo: true, stop.Token);
        Assert.IsFalse(waiting.IsCompleted);
        stop.Cancel();
        Assert.IsNull(await waiting);
    }

    [TestMethod]
    public async Task CancelledQuestion_StopsItsRequest()
    {
        var asked = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        shell.Answer = async (_, token) =>
        {
            token.Register(stopped.SetResult);
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return default;
        };
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        client.SignIn(Apple);
        using var cancellation = new CancellationTokenSource();

        var question = client.LibraryPlaylistsAsync(cancellation.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => question);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task ClosedClient_LeavesNoQuestionWaiting()
    {
        var asked = new TaskCompletionSource();
        shell.Answer = async (_, token) =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return default;
        };
        var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        var question = client.ArtistUrlAsync("Band");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        client.Dispose();
        await Assert.ThrowsAsync<OperationCanceledException>(() => question.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public async Task ManyQuestionsAtOnce_EachGetTheirOwnAnswer()
    {
        shell.Answer = async (request, _) =>
        {
            await Task.Yield();
            var term = Uri.UnescapeDataString(request.Url).Split("Band ")[1].Split(' ', '+', '&')[0];
            return await Json(200, $$"""{ "results": [ { "artistName": "Band {{term}}", "artistLinkUrl": "https://music.apple.com/us/artist/{{term}}" } ] }""");
        };
        using var client = new StreamingClient(folder, Path.Combine(folder, "cache"), shell);
        var urls = await Task.WhenAll(Enumerable.Range(1, 500).Select(n => client.ArtistUrlAsync($"Band {n}")));
        for (var n = 1; n <= urls.Length; n++) Assert.AreEqual($"https://music.apple.com/us/artist/{n}", urls[n - 1]);
    }

    [TestMethod]
    public async Task Stream_IsOpenedFromThePageItIsOn()
    {
        shell.Answer = (request, _) =>
        {
            CollectionAssert.Contains(request.OnlyTypes, "html");
            Assert.IsTrue(request.MaxBytes > 0);
            return Task.FromResult(new RiseResponse(200, "<video src='live.mp3'>"u8.ToArray()) { Url = "https://radio.example/en/listen", MediaType = "text/html" });
        };
        using var client = NewClient();
        Assert.AreEqual(new OpenedStream("https://radio.example/en/live.mp3", "https://radio.example/en/listen", null), await client.OpenStreamAsync("https://radio.example/"));

        shell.Answer = (_, _) => Json(404, "");
        var refused = await client.OpenStreamAsync("https://radio.example/gone");
        Assert.AreEqual(new StreamFailure(StreamFailureKind.Refused, 404), refused.Failure);
        shell.Answer = (_, _) => Json(0, "");
        var unreachable = await client.OpenStreamAsync("https://radio.example/off");
        Assert.AreEqual(StreamFailureKind.Unreachable, unreachable.Failure?.Kind);
    }

    [TestMethod]
    public async Task ArtistPage_IsReadAndItsPictureKept()
    {
        shell.Answer = (request, _) => request.Url.Contains("/artist/5")
            ? Json(200, """<script id="serialized-server-data">[]</script>""")
            : Json(200, """{ "results": [ { "artistName": "Band", "artistLinkUrl": "https://music.apple.com/us/artist/5" } ] }""");
        using var client = NewClient();
        var page = await client.ArtistPageAsync("Band", null, RequestPriority.List, folder);
        Assert.IsNotNull(page);
        Assert.IsNull(page.Video);
        Assert.IsTrue(shell.Requests.All(request => request.IsExtra));
        Assert.AreEqual("https://music.apple.com/us/artist/5", await client.ArtistUrlAsync("band"));
        Assert.IsNull(await client.ArtistPictureAsync("Band", ApplePicture.Logo, null, RequestPriority.Page, folder, null));
        client.ForgetPages();
        var playlist = new Uri("https://a.example/m.m3u8");
        Assert.AreEqual(playlist, await client.ArtworkStreamAsync(playlist, 600));
    }

    [TestMethod]
    public async Task Playable_PrefersTheListenersOwnCopyAndTheService()
    {
        using var client = NewClient();
        var track = new MusicTrack("Song", "Band", "Album", null, "https://p/clip.m4a", TimeSpan.FromSeconds(200)) { AppleMusicId = "1440" };
        Assert.AreEqual(@"C:\own.flac", await client.PlayableAsync(track with { LibraryPath = @"C:\own.flac" }));
        client.SignIn(Apple);
        Assert.AreEqual("applemusic://song/1440", await client.PlayableAsync(track));
        var first = await client.FirstPlayableAsync([track, track with { AppleMusicId = "7" }], asked: 1);
        Assert.AreEqual(new PlacedSong(1, "applemusic://song/7"), first);
        Assert.AreEqual("Song", client.TrackDetails("applemusic://song/7")?.Title);
        CollectionAssert.AreEqual(new[] { "applemusic://song/1440", null }, await client.PlayablesAsync([track, new MusicTrack("", "", "", null, null, TimeSpan.Zero)]));
        var links = await client.ExpandAsync([@"C:\own.flac", "https://open.spotify.com/user/nobody"]);
        CollectionAssert.Contains(links.Paths, @"C:\own.flac");
        Assert.IsNull(client.ToggleSpotifyMute());
        Assert.IsNull(client.ReadyStream("https://music.youtube.com/watch?v=AAAAAAAAAAA"));
        Assert.IsTrue(client.YtDlp.UserAgent.Length > 0);
        Assert.IsNull(await client.StreamInfoAsync("https://example.com/"));
    }

    [TestMethod]
    public async Task NewerRelease_IsFoundByNumber()
    {
        shell.Answer = (_, _) => Json(200, """
            [ { "draft": false, "prerelease": false, "tag_name": "v27.2.201", "html_url": "https://github.com/r/2" },
              { "draft": false, "prerelease": false, "tag_name": "v27.1.310", "html_url": "https://github.com/r/1" } ]
            """);
        using var client = NewClient();
        Assert.AreEqual(new AppRelease("27.1.310", "https://github.com/r/1"), await client.NewerReleaseAsync(new Version(27, 1, 309, 0)));
        Assert.IsNull(await client.NewerReleaseAsync(new Version(27, 1, 310, 0)));
        Assert.AreEqual(new AppRelease("27.2.201", "https://github.com/r/2"), await client.NewerReleaseAsync(new Version(27, 1, 201, 0)));
    }

    private StreamingClient NewClient() => new(folder, Path.Combine(folder, "cache"), shell);
}
