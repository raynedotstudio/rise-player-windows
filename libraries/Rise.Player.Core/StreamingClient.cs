using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Rise.Library;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Why a link gave nothing to play.</summary>
public enum StreamingProblem
{
    /// <summary>Not a link this service has.</summary>
    NotSupported,
    /// <summary>Playlists, mixes and library items need a sign-in.</summary>
    SignIn,
    SignInForStation,
    SignInForVideo,
    SessionExpired,
    NoTracks,
    StationUnavailable,
    VideoNotFound,
}

/// <summary>What a link plays. <paramref name="Problem"/> is set when that is nothing.</summary>
public sealed record StreamingResolution(MusicTrack[] Tracks, StreamingProblem? Problem);

/// <summary>The sound behind a YouTube link, and the browser name its address was signed for.</summary>
public sealed record DirectStream(string Url, string? UserAgent);

/// <summary>A song of a list that plays, and what plays it.</summary>
public sealed record PlacedSong(int Place, string Path);

/// <summary>Why a link gave less than it holds: what its service said, or null when there is nothing to play a video from.</summary>
public sealed record LeftOut(string Link, StreamingProblem? Problem);

/// <param name="LeftOut">The last thing worth telling the listener.</param>
public sealed record ExpandedLinks(string[] Paths, LeftOut? LeftOut);

/// <summary>Why a stream cannot be opened.</summary>
public enum StreamFailureKind
{
    /// <summary>The server answered with the HTTP status in <see cref="StreamFailure.Status"/>.</summary>
    Refused,
    Unreachable,
    Protected,
    ProtectedSmoothStreaming,
}

public sealed record StreamFailure(StreamFailureKind Kind, int Status = 0);

/// <summary>What to open for a stream's address.</summary>
/// <param name="RefererUrl">The page the media was found on, which its server may want to be named.</param>
public sealed record OpenedStream(string MediaUrl, string? RefererUrl, StreamFailure? Failure);

/// <summary>The listener's copy of yt-dlp, as the player engine needs to know it.</summary>
/// <param name="CacheFolder">yt-dlp's own cache, which saves work for every video; null when it cannot be used.</param>
/// <param name="UserAgent">What the app calls itself when it asks for a stream.</param>
public sealed record YtDlpInfo(bool IsInstalled, string? CacheFolder, string UserAgent);

/// <summary>What waits for a public page: a page the user has open comes before a long list filling in its pictures.</summary>
public enum RequestPriority
{
    Page,
    List
}

/// <summary>A picture an artist's page has.</summary>
public enum ApplePicture
{
    Photo,
    Logo
}

/// <summary>
/// What the fused library is doing: reading a service's library, how many songs it has (or has read so far), or that the
/// last read failed. <paramref name="Total"/> is how many a read will bring, or 0 while that is not known.
/// </summary>
/// <param name="Provider">Whose library it is; null while it adds nothing.</param>
public sealed record StreamingLibraryStatus(StreamingProvider? Provider, int SongCount, bool IsReading, bool ReadFailed, int Total = 0);

/// <summary>The songs the listener has liked on the services they are signed in to.</summary>
/// <param name="Unknown">The services that did not say, whose songs are not among these.</param>
public sealed record LikedSongs(PlaylistSong[] Songs, StreamingProvider[] Unknown);

/// <summary>A version of the app, and the page to get it from.</summary>
public sealed record AppRelease(string Version, string PageUrl);

/// <summary>A version of the Rust core that this app can load.</summary>
public sealed record CoreRelease(string Version, string Url);

/// <summary>
/// Who is signed in to the streaming services, and everything asked of them. What to ask and what the answers mean is
/// shared with the macOS and Linux apps. The questions may be asked from any thread, and
/// none does its work on the one that asks. Null is a service that gave no answer, or nobody signed in to it.
/// <para>
/// A question can throw <see cref="UnauthorizedAccessException"/> when the sign-in has expired, and
/// <see cref="InvalidOperationException"/> for an answer that makes no sense, only where its summary says so.
/// </para>
/// </summary>
public sealed class StreamingClient : IDisposable
{
    private readonly RiseClient client;

    /// <param name="folder">Where the sign-ins and the library are kept.</param>
    /// <param name="cacheFolder">Where to keep what can be found again.</param>
    /// <param name="coreDoes">What <paramref name="shell"/> is not asked to do.</param>
    public StreamingClient(string folder, string cacheFolder, IRiseClientShell shell, RiseCoreTasks coreDoes = RiseCoreTasks.None)
    {
        client = new RiseClient(folder, cacheFolder, shell, coreDoes);
        client.PlayerHappened += json =>
        {
            var happened = JsonSerializer.Deserialize(json, Json.PlayerEventDto)!;
            if (happened is { Kind: "remote", Song: { } song }) SongSentHere?.Invoke(this, new(song, happened.IsElsewhere));
            else if (happened.Kind == "devices") SpotifyDevicesChanged?.Invoke(this, EventArgs.Empty);
            else if (happened.Kind == "queue") SpotifyQueueChanged?.Invoke(this, EventArgs.Empty);
            else if (happened.Kind == "changed") PlayerChanged?.Invoke(this, EventArgs.Empty);
        };
        client.SessionChanged += provider => SessionChanged?.Invoke(this, JsonSerializer.Deserialize(provider, Json.StreamingProvider));
        client.LibraryChanged += () => LibraryChanged?.Invoke(this, EventArgs.Empty);
        client.LibraryStatusChanged += () => LibraryStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised after somebody signed in to a service, or out of it.</summary>
    public event EventHandler<StreamingProvider>? SessionChanged;

    /// <summary>Raised, on any thread, when the songs of the fused library are not the ones they were.</summary>
    public event EventHandler? LibraryChanged;

    /// <summary>The listener has put a song on from another of Spotify's apps, here or on another device.</summary>
    public event EventHandler<SentSong>? SongSentHere;

    /// <summary>Raised, on any thread, when a song was paused, resumed or moved from elsewhere, such as on a phone.</summary>
    public event EventHandler? PlayerChanged;

    /// <summary>Raised, on any thread, when <see cref="SpotifyDevices"/> has changed.</summary>
    public event EventHandler? SpotifyDevicesChanged;

    /// <summary>Raised, on any thread, when the listener has changed what comes next in one of Spotify's apps.</summary>
    public event EventHandler? SpotifyQueueChanged;

    /// <summary>Raised, on any thread, when <see cref="LibraryStatus"/> changes.</summary>
    public event EventHandler? LibraryStatusChanged;

    /// <summary>For a library catalogue that is to have the fused songs in it.</summary>
    public RiseClient Core => client;

    public void Dispose() => client.Dispose();

    /// <summary>
    /// The service's own player. There is one of each service at a time; it closes when it is disposed.
    /// </summary>
    /// <param name="view">What it runs in; null when the core has the web views.</param>
    public ServicePlayer OpenPlayer(StreamingProvider provider, IServiceWebView? view = null) => new(client, provider, view);

    // The sign-ins. These read a file and decrypt it when it has changed.

    /// <summary>The session of a service; null when nobody is signed in, or it has run out.</summary>
    public StreamingSession? Session(StreamingProvider provider) => client.Call("session", Of(provider), Json.StreamingSession);

    /// <summary>Whether somebody signed in, even if the token has run out since and has to be renewed.</summary>
    public bool HasSignedIn(StreamingProvider provider) => client.Call("hasSignedIn", Of(provider), Json.Boolean);

    /// <summary>The services that are signed in to, with the one that is to come first in front.</summary>
    public IReadOnlyList<StreamingProvider> SignedInProviders => client.Call("signedInProviders", null, Json.StreamingProviderArray) ?? [];

    /// <summary>
    /// Says which service comes before the others: a song that several have is shown and played from it, and it is the
    /// one that is searched. A file on this computer still comes first.
    /// </summary>
    public void PutFirst(StreamingProvider? provider) => Do("putFirst", With("provider", provider, Json.NullableStreamingProvider));

    public void SignIn(StreamingSession session) => Do("signIn", With("session", session, Json.StreamingSession));

    /// <summary>
    /// Replaces a session with a fresher one of the same listener, so nobody is told. Ignored after a sign-out.
    /// </summary>
    public void Renew(StreamingSession session) => Do("renew", With("session", session, Json.StreamingSession));

    public void SignOut(StreamingProvider provider) => Do("signOut", Of(provider));

    /// <summary>Signs out of Spotify unless its player is set up.</summary>
    public void KeepSetUp() => Do("keepSetUp", null);

    // What a link plays, and what a playlist's page shows.

    /// <summary>What an Apple Music or Spotify link plays. An album is read once a session.</summary>
    public async Task<StreamingResolution> CollectionAsync(string url, CancellationToken cancellationToken = default) =>
        (await AskAsync("collection", With("url", url), Json.StreamingResolution, cancellationToken).ConfigureAwait(false))!;

    public Task<StreamingPlaylistDetails?> PlaylistDetailsAsync(string url, CancellationToken cancellationToken = default) =>
        AskAsync("playlistDetails", With("url", url), Json.StreamingPlaylistDetails, cancellationToken);

    // Songs and albums from anywhere.

    /// <summary>
    /// The album and artist a song or album belongs to, by its queue path or its link. A song that its service has
    /// nothing to say about is searched for by its <see cref="TrackDetails"/>, here and below.
    /// </summary>
    public Task<StreamingItemOrigin?> OriginAsync(string pathOrUrl, CancellationToken cancellationToken = default) =>
        AskAsync("origin", With("pathOrUrl", pathOrUrl), Json.StreamingItemOrigin, cancellationToken);

    /// <summary>
    /// The music videos Apple Music lists for an album, which is found by one of its <paramref name="paths"/> (its link,
    /// or a song of it) or else by its name. Empty for one of Spotify's.
    /// </summary>
    public async Task<IReadOnlyList<StreamingHomeItem>> AlbumVideosAsync(
        string title, string artist, IEnumerable<string> paths, CancellationToken cancellationToken = default) =>
        await AskAsync("albumVideos", Named(title, artist).Add("paths", paths.ToArray(), Json.StringArray),
            Json.StreamingHomeItemArray, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>The looping video Spotify shows for an album from any service.</summary>
    public Task<string?> CanvasAsync(string title, string artist, string? albumUrl, CancellationToken cancellationToken = default) =>
        AskAsync("canvas", Named(title, artist).Add("albumUrl", albumUrl), Json.String, cancellationToken);

    /// <summary>The looping video Spotify shows for a song from any service; null when it has none or is not signed in.</summary>
    public Task<string?> SongCanvasAsync(string title, string artist, string? path, CancellationToken cancellationToken = default) =>
        AskAsync("songCanvas", Named(title, artist).Add("path", path), Json.String, cancellationToken);

    /// <summary>The links of the pictures on the artist's Spotify page; none while it is not signed in.</summary>
    public Task<string[]?> ArtistPicturesAsync(string name, CancellationToken cancellationToken = default) =>
        AskAsync("artistPictures", With("name", name), Json.StringArray, cancellationToken);

    /// <summary>The page that sells an Apple Music song in the iTunes Store. Throws as the class says.</summary>
    public Task<string?> StorePageAsync(string path, CancellationToken cancellationToken = default) =>
        AskAsync("storePage", With("path", path), Json.String, cancellationToken);

    /// <summary>
    /// The HTML that shows an item of Apple Music on a web page, by its link or queue path; null when Apple has no public
    /// page for it. Throws as the class says.
    /// </summary>
    /// <param name="ofAlbum">The item is a song that stands for its album.</param>
    public Task<string?> EmbedCodeAsync(string item, bool ofAlbum, CancellationToken cancellationToken = default) =>
        AskAsync("embedCode", With("item", item).Add("ofAlbum", ofAlbum, Json.Boolean), Json.String, cancellationToken);

    /// <summary>
    /// A few songs for Smart queue to play after <paramref name="playing"/>, by path: what a signed-in service recommends,
    /// or else songs alike from the library. None is given twice, nor one that is queued already from any source.
    /// </summary>
    /// <param name="library">Null when it cannot be read.</param>
    /// <param name="playing">With the title and artist the player shows, for a song nothing else knows.</param>
    /// <param name="taste">From <see cref="RiseSettings.Taste"/>.</param>
    /// <param name="isOnline">Whether to ask the services.</param>
    public Task<string[]> MoreSongsAsync(
        RiseHubCatalog? library, NamedSong playing, IEnumerable<NamedSong> queued, JsonElement taste, bool isOnline, CancellationToken cancellationToken = default) =>
        MoreAsync(library, With("playing", playing, Json.NamedSong).Add("queued", queued.ToArray(), Json.NamedSongArray)
            .Add("taste", taste, Json.JsonElement).Add("isOnline", isOnline), cancellationToken);

    private async Task<string[]> MoreAsync(RiseHubCatalog? library, RiseArguments arguments, CancellationToken cancellationToken) =>
        await client.AskAsync("moreSongs", library, arguments, Json.StringArray, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>The page of a song's album: the library's, or else its streaming service's.</summary>
    internal async Task<AlbumPlace> AlbumPlaceAsync(
        RiseHubCatalog? library, IEnumerable<string> paths, string title, string artist, bool isOnline, CancellationToken cancellationToken) =>
        (await client.AskAsync("albumPlace", library, Named(title, artist).Add("paths", paths.ToArray(), Json.StringArray).Add("isOnline", isOnline),
            Json.AlbumPlace, cancellationToken).ConfigureAwait(false))!;

    /// <summary>The page of the artist of a song or album, or of the artist that a link leads to.</summary>
    internal async Task<ArtistPlace> ArtistPlaceAsync(
        RiseHubCatalog? library, IEnumerable<string> paths, string title, string artist, bool isOnline, CancellationToken cancellationToken) =>
        (await client.AskAsync("artistPlace", library, Named(title, artist).Add("paths", paths.ToArray(), Json.StringArray).Add("isOnline", isOnline),
            Json.ArtistPlace, cancellationToken).ConfigureAwait(false))!;

    /// <summary>A row for each item of a playlist, also for those the library does not have.</summary>
    internal async Task<HubEntry[]> PlaylistRowsAsync(RiseHubCatalog? library, IEnumerable<string> paths) =>
        await client.AskAsync("playlistRows", library, With("paths", paths.ToArray(), Json.StringArray), Json.HubEntryArray).ConfigureAwait(false) ?? [];

    /// <summary>Other albums by the artist of an album, without other editions of it.</summary>
    /// <param name="url">The album's own page on Apple Music, which tells artists of one name apart.</param>
    internal async Task<MoreAlbums> MoreAlbumsAsync(RiseHubCatalog? library, string title, string artist, string? url, CancellationToken cancellationToken) =>
        (await client.AskAsync("moreAlbums", library, Named(title, artist).Add("url", url), Json.MoreAlbums, cancellationToken).ConfigureAwait(false))!;

    /// <summary>What songs are called, for Smart queue: as the library has them, or else as they were noted.</summary>
    internal async Task<NamedSong[]> NamesOfAsync(RiseHubCatalog? library, IEnumerable<string> paths) =>
        await client.AskAsync("namesOf", library, With("paths", paths.ToArray(), Json.StringArray), Json.NamedSongArray).ConfigureAwait(false) ?? [];

    /// <summary>Notes what the streamed songs of playlists are called, where nothing else says.</summary>
    internal void NoteSongs(IEnumerable<PlaylistSong> songs) => Do("noteSongs", With("songs", songs.ToArray(), Json.PlaylistSongArray));

    /// <summary>A link to share of an item: its own page on the service, or else a search for it there.</summary>
    internal async Task<string> ShareLinkAsync(ShareLinkService service, LibraryHubKind kind, string title, string artist, string? path) =>
        (await AskAsync("shareLink", Named(title, artist).Add("service", service, Json.ShareLinkService).Add("kind", NameOf(kind)).Add("path", path),
            Json.String, CancellationToken.None).ConfigureAwait(false))!;

    /// <summary>What MusicBrainz knows of the audio CD with this disc id.</summary>
    public Task<CdLookupRelease?> DiscReleaseAsync(string discId, int trackCount, CancellationToken cancellationToken = default) =>
        AskAsync("discRelease", With("discId", discId).Add("trackCount", trackCount), Json.CdLookupRelease, cancellationToken);

    /// <summary>The front cover of a MusicBrainz release; null when there is none, or it does not come in time.</summary>
    public Task<byte[]?> DiscCoverAsync(string releaseId, CancellationToken cancellationToken = default) =>
        FileAsync("discCover", With("releaseId", releaseId), cancellationToken);

    /// <summary>A file at a public address; null when there is none, or it is larger than <paramref name="maxBytes"/>.</summary>
    public Task<byte[]?> DownloadAsync(string url, int maxBytes, CancellationToken cancellationToken = default) =>
        FileAsync("download", With("url", url).Add("maxBytes", maxBytes), cancellationToken);

    /// <summary>The whole video behind a playlist that <see cref="ArtworkStreamAsync"/> gave.</summary>
    /// <exception cref="InvalidOperationException">The video is in several files, or could not be downloaded.</exception>
    public Task<byte[]> ArtworkFileAsync(Uri playlist, CancellationToken cancellationToken = default) =>
        client.AskForBytesAsync("artworkFile", With("playlist", playlist.AbsoluteUri), cancellationToken);

    private async Task<byte[]?> FileAsync(string method, RiseArguments arguments, CancellationToken cancellationToken) =>
        await client.AskForBytesAsync(method, arguments, cancellationToken).ConfigureAwait(false) is { Length: > 0 } file ? file : null;

    /// <summary>The app's latest release when that is newer than <paramref name="current"/>.</summary>
    public Task<AppRelease?> NewerReleaseAsync(Version current) =>
        AskAsync("newerRelease", With("current", current.ToString()), Json.AppRelease, CancellationToken.None);

    /// <summary>The newest core this app can load, when that is newer than the one it runs on. Throws when nobody could be asked.</summary>
    public Task<CoreRelease?> NewerCoreAsync() => AskAsync("newerCore", new(), Json.CoreRelease, CancellationToken.None);

    /// <summary>Downloads a core for the next start to load. Throws with a message fit to show.</summary>
    public async Task InstallCoreAsync(CoreRelease release)
    {
        var version = await AskAsync("installCore", With("url", release.Url).Add("folder", RiseCoreFiles.Folder), Json.String, CancellationToken.None).ConfigureAwait(false);
        RiseCoreFiles.Use(Version.Parse(version!));
    }

    // See ExtensionPackages.
    internal async Task<CatalogEntry[]> NewerExtensionsAsync(ExtensionHostDto host, bool withMissing) =>
        await AskAsync("newerExtensions", With("host", host, Json.ExtensionHostDto).Add("withMissing", withMissing), Json.CatalogEntryArray, CancellationToken.None).ConfigureAwait(false) ?? [];

    internal async Task<ExtensionListing> InstallExtensionAsync(ExtensionHostDto host, string url) =>
        (await AskAsync("installExtension", With("host", host, Json.ExtensionHostDto).Add("url", url), Json.ExtensionListing, CancellationToken.None).ConfigureAwait(false))!;

    // What plays an item.

    /// <summary>
    /// A path that plays a song or video in full where that can be had, or else its preview clip: from the library, a
    /// service's own player, or its upload on YouTube. Null when nothing plays it.
    /// </summary>
    public Task<string?> PlayableAsync(MusicTrack track, CancellationToken cancellationToken = default) =>
        AskAsync("playable", With("track", track, Json.MusicTrack), Json.String, cancellationToken);

    /// <summary>
    /// The song of a list to start with: the one <paramref name="asked"/> for, or else the first that plays. Null when
    /// none does. What it is called is noted, here and below.
    /// </summary>
    public Task<PlacedSong?> FirstPlayableAsync(IReadOnlyList<MusicTrack> tracks, int asked, CancellationToken cancellationToken = default) =>
        AskAsync("firstPlayable", With("tracks", tracks.ToArray(), Json.MusicTrackArray).Add("asked", Math.Max(0, asked)), Json.PlacedSong, cancellationToken);

    /// <summary>The path that plays each of <paramref name="tracks"/>; null for one that nothing does. They are looked up a few at a time.</summary>
    public async Task<string?[]> PlayablesAsync(IEnumerable<MusicTrack> tracks, CancellationToken cancellationToken = default) =>
        (await AskAsync("playables", With("tracks", tracks.ToArray(), Json.MusicTrackArray), Json.StringArray, cancellationToken).ConfigureAwait(false))!;

    /// <summary>
    /// Replaces the links to albums, playlists and songs of a service among <paramref name="paths"/> by what plays the
    /// songs behind them.
    /// </summary>
    public async Task<ExpandedLinks> ExpandAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default) =>
        (await AskAsync("expand", With("paths", paths.ToArray(), Json.StringArray), Json.ExpandedLinks, cancellationToken).ConfigureAwait(false))!;

    /// <summary>Another path for a song that its service's own player could not play.</summary>
    public Task<string?> FallbackAsync(string path, CancellationToken cancellationToken = default) =>
        AskAsync("fallback", With("path", path), Json.String, cancellationToken);

    public YtDlpInfo YtDlp => client.Call("ytDlp", null, Json.YtDlpInfo)!;

    /// <summary>The stream behind a YouTube link, for the engine to open at once; null when yt-dlp cannot find one.</summary>
    public Task<DirectStream?> DirectStreamAsync(string watchUrl, bool isUrgent, CancellationToken cancellationToken = default) =>
        AskAsync("directStream", With("url", watchUrl).Add("isUrgent", isUrgent), Json.DirectStream, cancellationToken);

    /// <summary>The stream behind a YouTube link when it is here already.</summary>
    public DirectStream? ReadyStream(string watchUrl) => client.Call("readyStream", With("url", watchUrl), Json.DirectStream);

    /// <summary>Forgets a stream that did not play.</summary>
    public void ForgetStream(string watchUrl) => Do("forgetStream", With("url", watchUrl));

    /// <summary>Finds out what to open for any other stream's address.</summary>
    public async Task<OpenedStream> OpenStreamAsync(string url, CancellationToken cancellationToken = default) =>
        (await AskAsync("openStream", With("url", url), Json.OpenedStream, cancellationToken).ConfigureAwait(false))!;

    /// <summary>Looks up what a stream will need, so that it starts at once when its turn comes. Anything else needs nothing.</summary>
    public Task PrepareStreamAsync(string url) => AskAsync("prepareStream", With("url", url), Json.JsonElement, CancellationToken.None);

    /// <summary>What a YouTube link is called; null for any other link.</summary>
    public Task<RemoteTrackInfo?> StreamInfoAsync(string url, CancellationToken cancellationToken = default) =>
        AskAsync("streamInfo", With("url", url), Json.RemoteTrackInfo, cancellationToken);

    // What songs without a file are called, by the path that plays them.

    /// <summary>Notes what the song at <paramref name="path"/> is called.</summary>
    public void SetTrackDetails(string path, RemoteTrackInfo details) =>
        Do("setTrackDetails", At(path).Add("details", details, Json.RemoteTrackInfo));

    /// <summary>
    /// Notes the song that the station at <paramref name="path"/> has moved on to, and gives what to show. A live broadcast
    /// may name no song or artist, and then shows as its station.
    /// </summary>
    public RemoteTrackInfo NoteStationSong(string path, RemoteTrackInfo song) =>
        client.Call("noteStationSong", At(path).Add("song", song, Json.RemoteTrackInfo), Json.RemoteTrackInfo)!;

    /// <summary>What the song at <paramref name="path"/> is called: what was noted, or else what the fused library says.</summary>
    public RemoteTrackInfo? TrackDetails(string path) => client.Call("trackDetails", At(path), Json.RemoteTrackInfo);

    /// <summary>The picture of the song at <paramref name="path"/> when it is here already.</summary>
    public byte[]? ReadyArtwork(string path) => ArtworkOf(path) is not { } url ? null
        : Shared(url) ?? Share(url, client.CallForBytes("readyArtwork", At(path)));

    /// <summary>The picture of the song at <paramref name="path"/>. The songs of an album share one download.</summary>
    public async Task<byte[]?> TrackArtworkAsync(string path, CancellationToken cancellationToken = default)
    {
        if (ArtworkOf(path) is { } known && Shared(known) is { } picture) return picture;
        var found = await client.AskForBytesAsync("trackArtwork", At(path), cancellationToken).ConfigureAwait(false);
        // Where it is can have been looked up only now.
        return ArtworkOf(path) is { } url ? Share(url, found) : null;
    }

    /// <summary>What is known of an item without waiting for anything.</summary>
    public SongDetails Song(string path) => client.Call("song", At(path), Json.SongDetails)!;

    /// <summary>What a song's file says, which can take a while to read. It is remembered.</summary>
    public SongDetails ReadSong(string path) => client.Call("readSong", At(path), Json.SongDetails)!;

    /// <summary>Has the next <see cref="ReadSong"/> come from the file, which was edited.</summary>
    public void ForgetSong(string path) => Do("forgetSong", At(path));

    /// <summary>What to show while an item opens. Null for what opens at once, or says itself what it is.</summary>
    public SongDetails? OpeningDetails(string path) => client.Call("openingDetails", At(path), Json.SongDetails);

    /// <summary>The picture inside a song's file. The songs of an album share it.</summary>
    public byte[]? CoverOf(SongDetails song) => song.Cover is not { } key ? null
        : Shared(key) ?? Share(key, client.CallForBytes("songCover", With("cover", key)));

    private string? ArtworkOf(string path) => TrackDetails(path)?.ArtworkUrl is { Length: > 0 } url ? url : null;

    // A long queue shows the picture of an album many times, which must not be as many copies of it.
    private readonly ConcurrentDictionary<string, WeakReference<byte[]>> pictures = new();

    private byte[]? Shared(string url) => pictures.TryGetValue(url, out var known) && known.TryGetTarget(out var picture) ? picture : null;

    private byte[]? Share(string url, byte[] picture)
    {
        if (picture.Length == 0) return null;
        if (pictures.Count >= 256)
            foreach (var (gone, known) in pictures)
                if (!known.TryGetTarget(out _)) pictures.TryRemove(gone, out _);
        pictures[url] = new WeakReference<byte[]>(picture);
        return picture;
    }

    // Apple Music's public pages, which need no sign-in. Those without a folder are not kept on disk. Null is a request
    // that failed; an artist or album Apple does not have gives an empty page.

    /// <summary>The page of the artist with exactly this name. The artist's Apple Music id saves a search.</summary>
    public Task<AppleMusicPage?> ArtistPageAsync(string name, string? id, RequestPriority priority, string? folder, CancellationToken cancellationToken = default) =>
        AskAsync("artistPage", With("name", name).Add("id", id).Add("priority", priority, Json.RequestPriority).Add("folder", folder), Json.AppleMusicPage, cancellationToken);

    /// <summary>The page at <paramref name="url"/> when that is known, or else of the album with exactly this title.</summary>
    public Task<AppleMusicPage?> AlbumPageAsync(string title, string artist, string? url, string? folder, CancellationToken cancellationToken = default) =>
        AskAsync("albumPage", Named(title, artist).Add("url", url).Add("folder", folder), Json.AppleMusicPage, cancellationToken);

    public Task<string?> ArtistUrlAsync(string name) => AskAsync("artistUrl", With("name", name), Json.String, CancellationToken.None);

    /// <summary>An artist's albums from the public search, in every edition.</summary>
    public async Task<IReadOnlyList<CatalogAlbum>?> PublicArtistAlbumsAsync(string name, CancellationToken cancellationToken = default) =>
        await AskAsync("publicArtistAlbums", With("name", name), Json.CatalogAlbumArray, cancellationToken).ConfigureAwait(false);

    /// <summary>The stream of a page's motion artwork that suits the size it is shown at, in physical pixels.</summary>
    public async Task<Uri> ArtworkStreamAsync(Uri playlist, int shownSize, CancellationToken cancellationToken = default) =>
        new((await AskAsync("artworkStream", With("url", playlist.AbsoluteUri).Add("shownSize", shownSize), Json.String, cancellationToken).ConfigureAwait(false))!);

    /// <summary>An artist's picture as a file in <paramref name="folder"/>; null when Apple has none.</summary>
    public Task<string?> ArtistPictureAsync(string name, ApplePicture picture, string? id, RequestPriority priority, string folder, string? pagesFolder) =>
        AskAsync("artistPicture", With("name", name).Add("picture", picture, Json.ApplePicture).Add("id", id)
            .Add("priority", priority, Json.RequestPriority).Add("folder", folder).Add("pagesFolder", pagesFolder), Json.String, CancellationToken.None);

    /// <summary>
    /// The file of a small copy of a cover, which fills a square of <paramref name="pixels"/>. The cover is a web address
    /// or a file. Null when it cannot be had.
    /// </summary>
    public Task<string?> SmallCoverAsync(string cover, int pixels, string folder) =>
        AskAsync("smallCover", With("cover", cover).Add("pixels", pixels).Add("folder", folder), Json.String, CancellationToken.None);

    /// <summary>The top of the page of the artist with exactly this name; null when it has neither motion artwork nor a colour.</summary>
    /// <param name="motion">How large motion artwork is shown, in physical pixels; null to go without.</param>
    public Task<PageHero?> ArtistHeroAsync(string name, string? id, string? folder, int? motion, CancellationToken cancellationToken = default) =>
        AskAsync("artistHero", With("name", name).Add("id", id).Add("folder", folder).Add("motion", motion, Json.NullableInt32), Json.PageHero, cancellationToken);

    /// <summary>As <see cref="ArtistHeroAsync"/>, for the page of an album, or of the playlist at <paramref name="url"/>.</summary>
    public Task<PageHero?> AlbumHeroAsync(string title, string artist, string? url, string? folder, int? motion, CancellationToken cancellationToken = default) =>
        AskAsync("albumHero", Named(title, artist).Add("url", url).Add("folder", folder).Add("motion", motion, Json.NullableInt32), Json.PageHero, cancellationToken);

    /// <summary>The top of the first album with motion artwork among some songs; null when none of the first few has any.</summary>
    public Task<PageHero?> FirstMovingAlbumAsync(SongOnAlbum[] songs, string? folder, int motion, CancellationToken cancellationToken = default) =>
        AskAsync("firstMovingAlbum", With("songs", songs, Json.SongOnAlbumArray).Add("folder", folder).Add("motion", motion), Json.PageHero, cancellationToken);

    /// <summary>
    /// The colour of a picture at a web address or in a file: a deep shade for the background of a page, which is grey when there is no
    /// other, or else its liveliest colour, if it has any.
    /// </summary>
    public Task<int?> PictureColourAsync(Uri picture, bool forPage) =>
        AskAsync("pictureColour", With("picture", picture.IsFile ? picture.LocalPath : picture.AbsoluteUri).Add("for", forPage ? "page" : "accent"),
            Json.NullableInt32, CancellationToken.None);

    /// <summary>The file of a still of a video, kept in <paramref name="folder"/>; null when it has none.</summary>
    public Task<string?> VideoStillAsync(string video, string folder) =>
        AskAsync("videoStill", With("video", video).Add("folder", folder), Json.String, CancellationToken.None);

    /// <summary>Forgets which videos have stills, after those on disk were cleared.</summary>
    public void ForgetStills() => Do("forgetStills", null);

    /// <summary>The songs an item stands for as far as they are known without asking a service; null when it has to be asked.</summary>
    internal PlaylistSong[]? KnownSongs(RiseHubCatalog? library, SongsEntry entry) =>
        client.Call("knownSongs", library, With("entry", entry, Json.SongsEntry), Json.PlaylistSongArray);

    /// <summary>The songs, asking the service when it has to.</summary>
    /// <param name="all">Whether music videos and songs that have to be looked for elsewhere are among them.</param>
    internal async Task<FoundSongs> SongsOfAsync(RiseHubCatalog? library, SongsEntry entry, bool all) =>
        (await client.AskAsync("songsOf", library, With("entry", entry, Json.SongsEntry).Add("all", all), Json.FoundSongs).ConfigureAwait(false))!;

    /// <summary>Forgets the pages and pictures read this session, after the ones on disk were cleared.</summary>
    public void ForgetPages() => Do("forgetPages", null);

    // The whole catalogue of the service that comes first.

    public Task<StreamingSearchResults?> SearchAsync(string term, CancellationToken cancellationToken = default) =>
        AskAsync("search", With("term", term), Json.StreamingSearchResults, cancellationToken);

    /// <summary>A page to search from.</summary>
    public SearchPage OpenSearchPage() => new(this, client.Call("searchPage.open", null, Json.Int64));

    internal void CloseSearchPage(long page) => Do("searchPage.close", new RiseArguments().Add("page", page));

    internal SearchStep? AskSearchPage(string what, RiseArguments arguments) => client.Call("searchPage." + what, arguments, Json.SearchStep);

    /// <summary>The next results of one kind after the <paramref name="first"/> that <see cref="SearchAsync"/> gave.</summary>
    public async Task<IReadOnlyList<StreamingHomeItem>?> SearchFurtherAsync(
        string term, SearchCategory category, IEnumerable<StreamingHomeItem> first, CancellationToken cancellationToken = default) =>
        await AskAsync("searchFurther", With("term", term).Add("category", category, Json.SearchCategory)
            .Add("known", first.Select(item => item.Id).ToArray(), Json.StringArray), Json.StreamingHomeItemArray, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The catalogue's page for an artist. <paramref name="known"/> is the artist a page was opened from; without it, or
    /// when that is on another service, the artist is found by exact name.
    /// </summary>
    public async Task<StreamingArtistPage?> ArtistAsync(string name, StreamingArtistRef? known, CancellationToken cancellationToken = default)
    {
        var arguments = With("name", name).Add("known", known, Json.StreamingArtistRef!);
        if (await AskAsync("artist", arguments, Json.ArtistStartDto, cancellationToken).ConfigureAwait(false) is not { } found) return null;
        return new StreamingArtistPage(found.Start, found.HasMore ? WholeAsync(found) : Task.FromResult(found.Start));
    }

    private async Task<StreamingArtistCatalog> WholeAsync(ArtistStartDto artist)
    {
        try
        {
            return await AskAsync("artistWhole", With("key", artist.Key), Json.StreamingArtistCatalog, CancellationToken.None).ConfigureAwait(false) ?? artist.Start;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The app is closing.
            return artist.Start;
        }
    }

    /// <summary>The albums of an artist, who is the one of <paramref name="albumUrl"/> when that is known.</summary>
    public async Task<IReadOnlyList<CatalogAlbum>?> ArtistAlbumsAsync(string artist, string? albumUrl, CancellationToken cancellationToken = default) =>
        await AskAsync("artistAlbums", With("artist", artist).Add("albumUrl", albumUrl), Json.CatalogAlbumArray, cancellationToken).ConfigureAwait(false);

    /// <summary>The songs of an artist's releases, newest release first. Records the artist only appears on are left out.</summary>
    public async Task<IReadOnlyList<StreamingAlbumSongs>?> SongsOfAsync(StreamingArtistCatalog artist, CancellationToken cancellationToken = default) =>
        await AskAsync("songsOf", With("releases", [.. artist.Albums, .. artist.Singles, .. artist.LiveAlbums, .. artist.Compilations], Json.StreamingHomeItemArray), Json.StreamingAlbumSongsArray, cancellationToken).ConfigureAwait(false);

    // The listener's own pages, library and account.

    /// <summary>What a tab of the Explore page shows. Throws as the class says.</summary>
    /// <param name="chip">The <see cref="StreamingChip.Id"/> that Spotify's Home is narrowed to; empty for all of it.</param>
    /// <param name="country">For the public pages.</param>
    public async Task<StreamingHomeFeed> HomeAsync(
        StreamingProvider provider, ExploreTab tab, string chip, string country, StreamingHomeTitles titles, CancellationToken cancellationToken = default) =>
        (await AskAsync("home", Of(provider).Add("tab", tab, Json.ExploreTab).Add("chip", chip).Add("country", country).Add("titles", titles, Json.StreamingHomeTitles),
            Json.StreamingHomeFeed, cancellationToken).ConfigureAwait(false))!;

    /// <summary>The concerts an artist has coming up; empty when there are none or they could not be read.</summary>
    /// <param name="id">The artist's Apple Music id, when it is known.</param>
    public async Task<IReadOnlyList<UpcomingConcert>> ArtistConcertsAsync(string name, string? id, string country, CancellationToken cancellationToken = default) =>
        await AskAsync("artistConcerts", With("name", name).Add("id", id).Add("country", country), Json.UpcomingConcertArray, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>The address of an artist's own Apple Music station; null when there is none, or nobody is signed in to play it.</summary>
    /// <param name="id">The artist's Apple Music id, when it is known.</param>
    public Task<string?> ArtistStationAsync(string name, string? id, CancellationToken cancellationToken = default) =>
        AskAsync("artistStation", With("name", name).Add("id", id), Json.String, cancellationToken);

    /// <summary>The country to show concerts for: the Apple Music account's, else the Spotify account's, else <paramref name="fallback"/>.</summary>
    public async Task<string> ConcertCountryAsync(string fallback, CancellationToken cancellationToken = default) =>
        await AskAsync("concertCountry", With("country", fallback), Json.String, cancellationToken).ConfigureAwait(false) ?? fallback;

    /// <summary>
    /// Apple Music's concerts near a place, or else those in the big cities of a country, those in <paramref name="city"/>
    /// first. Throws as the class says.
    /// </summary>
    /// <param name="place">A geohash; null when it is not known.</param>
    public async Task<ConcertsPage> ConcertsPageAsync(
        string? place, string? city, string country, StreamingHomeTitles titles, CancellationToken cancellationToken = default) =>
        (await AskAsync("concertsPage", With("place", place).Add("city", city).Add("country", country).Add("titles", titles, Json.StreamingHomeTitles),
            Json.ConcertsPage, cancellationToken).ConfigureAwait(false))!;

    /// <summary>Those of an artist's concerts that are near a place, which is a geohash; empty when signed out or they could not be read.</summary>
    public async Task<IReadOnlyList<LocalConcert>> ArtistNearbyConcertsAsync(string name, string? id, string place, string country, CancellationToken cancellationToken = default) =>
        await AskAsync("artistNearbyConcerts", With("name", name).Add("id", id).Add("place", place).Add("country", country), Json.LocalConcertArray, cancellationToken).ConfigureAwait(false) ?? [];

    /// <summary>What Apple Music's public page of a concert says; null when it could not be read.</summary>
    public Task<ConcertDetails?> ConcertAsync(string url, CancellationToken cancellationToken = default) =>
        AskAsync("concert", With("url", url), Json.ConcertDetails, cancellationToken);

    /// <summary>
    /// Turns the fused library on or off: the songs saved in the libraries of the services signed in to, which join the app's own.
    /// They are read in the background and kept for the next start. The first call reads the ones that were kept, so
    /// make it off the UI thread.
    /// </summary>
    /// <param name="coverFolder">Where to keep pictures whose links would stop working.</param>
    public void FuseLibrary(bool isOn, string coverFolder) => Do("fuseLibrary", With("isOn", isOn, Json.Boolean).Add("coverFolder", coverFolder));

    /// <summary>What it does with the library that is being read, or else with the first.</summary>
    public StreamingLibraryStatus LibraryStatus => client.Call("libraryStatus", null, Json.StreamingLibraryStatus)!;

    /// <summary>What it does with the library of each service, in the order of <see cref="SignedInProviders"/>.</summary>
    public IReadOnlyList<StreamingLibraryStatus> LibraryStatuses => client.Call("libraryStatuses", null, Json.StreamingLibraryStatusArray) ?? [];

    /// <summary>The services whose songs are in the library now; empty when the fused library adds none.</summary>
    public IReadOnlyList<StreamingProvider> FusedProviders => client.Call("fusedProviders", null, Json.StreamingProviderArray) ?? [];

    /// <summary>The cover of a song that is or was in the fused library.</summary>
    public string? LibraryCover(string path) => client.Call("libraryCover", At(path), Json.String);

    /// <summary>The songs the listener has liked: Spotify's Liked Songs, and Apple Music's favourites.</summary>
    public async Task<LikedSongs> LikedSongsAsync(CancellationToken cancellationToken = default) =>
        (await AskAsync("likedSongs", null, Json.LikedSongs, cancellationToken).ConfigureAwait(false))!;

    /// <summary>The playlists in the listener's libraries on the services they are signed in to, in their order.</summary>
    public async Task<IReadOnlyList<StreamingHomeItem>?> LibraryPlaylistsAsync(CancellationToken cancellationToken = default) =>
        await AskAsync("libraryPlaylists", null, Json.StreamingHomeItemArray, cancellationToken).ConfigureAwait(false);

    /// <summary>Who is signed in to a service; null when nobody is, or the service does not say.</summary>
    public Task<StreamingAccountProfile?> AccountAsync(StreamingProvider provider, CancellationToken cancellationToken = default) =>
        AskAsync("account", With("provider", provider, Json.StreamingProvider), Json.StreamingAccountProfile, cancellationToken);

    // Signing in on a service's own page. The app shows the page, and what is found there is read by the core.

    /// <summary>What a browser that keeps its data in the players' folder has to be started with.</summary>
    public static string BrowserArguments => Ask("browser.arguments", new(), Json.String)!;

    /// <summary>Starts a sign-in, one at a time.</summary>
    public StreamingSignInPage BeginSignIn(StreamingProvider provider) => client.Call("beginSignIn", Of(provider), Json.StreamingSignInPage)!;

    /// <summary>Says that the page is opened anew, perhaps for another account.</summary>
    public void LeaveSignInPage() => Do("leaveSignInPage", null);

    /// <summary>What to do next, by what the page has now.</summary>
    public async Task<StreamingSignInStep> LookAtSignInAsync(StreamingProvider provider, StreamingSignInLook look, CancellationToken cancellationToken = default) =>
        (await AskAsync("lookAtSignIn", Of(provider).Add("look", look, Json.StreamingSignInLook), Json.StreamingSignInStep, cancellationToken).ConfigureAwait(false))!;

    // Soloist, Spotify's player without a browser. The players use it by themselves once it is set up.

    public SoloistStatus SoloistStatus => client.Call("soloist.status", null, Json.SoloistStatus);

    /// <summary>The devices that Spotify can play on now, with this computer first. Empty while Spotify's player does not run.</summary>
    public IReadOnlyList<SpotifyDevice> SpotifyDevices => client.Call("spotify.devices", null, Json.SpotifyDeviceArray) ?? [];

    /// <summary>Moves what plays to another device, or back to this computer. False when Spotify did not do so.</summary>
    public Task<bool> PlaySpotifyOnAsync(string deviceId) => AskAsync("spotify.playOn", With("id", deviceId), Json.Boolean, CancellationToken.None);

    /// <summary>Gives Spotify the songs after the one that plays, for its other apps to show and go on with.</summary>
    public void SetSpotifyQueue(string[] songs) => client.Call("spotify.setQueue", With("songs", songs, Json.StringArray), Json.String);

    /// <summary>What Spotify has after this song, which the queue is to have then. Null when it did not say.</summary>
    public Task<string[]?> SpotifyQueueAsync(string path) => AskAsync("spotify.queue", At(path), Json.StringArray, CancellationToken.None);

    /// <summary>What a Spotify song is called and where its cover is, looked up when that is not known yet.</summary>
    public Task<RemoteTrackInfo?> SpotifyDetailsAsync(string path) => AskAsync("spotify.details", At(path), Json.RemoteTrackInfo, CancellationToken.None);

    /// <summary>Changes the volume, from 0 to 100, of the other device that plays.</summary>
    public void SetSpotifyVolume(int volume) => client.Call("spotify.setVolume", new RiseArguments().Add("volume", volume), Json.String);

    /// <summary>Turns that device to nothing, or back to what it was. Gives its volume now, or null when it has none.</summary>
    public int? ToggleSpotifyMute() => client.Call("spotify.toggleMute", null, Json.NullableInt32);

    /// <summary>The page to get the key from, in the browser that the listener signed in to Spotify with.</summary>
    public SoloistKeyPage SoloistKeyPage => client.Call("soloist.keyPage", null, Json.SoloistKeyPage)!;

    /// <summary>What to do next, by what <see cref="SoloistKeyPage.Look"/> gave.</summary>
    public async Task<SoloistKeyStep> LookAtSoloistKeyAsync(string look, CancellationToken cancellationToken = default) =>
        (await AskAsync("soloist.lookAtKey", With("look", look), Json.SoloistKeyStep, cancellationToken).ConfigureAwait(false))!;

    /// <summary>Downloads it, gives it the listener's key and starts it. Null when that went well.</summary>
    public Task<SoloistProblem?> SetUpSoloistAsync(string key, CancellationToken cancellationToken = default) =>
        AskAsync("soloist.setUp", With("key", key), Json.NullableSoloistProblem, cancellationToken);

    /// <summary>Starts it unless it runs already.</summary>
    public void RetrySoloist() => Do("soloist.retry", null);

    /// <summary>Goes back to the web player, and forgets the key and the sign-in.</summary>
    public void ForgetSoloist() => Do("soloist.forget", null);

    /// <summary>
    /// Asks for something by the name it has in <c>rise-player-core/rise-ffi/src/client.rs</c>, for an extension that knows what
    /// it asked for. Throws as the class says.
    /// </summary>
    public Task<JsonElement> AskAsync(string method, JsonElement arguments, CancellationToken cancellationToken = default) =>
        AskAsync(method, RiseArguments.Of(arguments), Json.JsonElement, cancellationToken);

    private void Do(string method, RiseArguments? arguments) => client.Call(method, arguments, Json.String);

    internal Task<T?> AskAsync<T>(string method, RiseArguments? arguments, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        client.AskAsync(method, arguments, type, cancellationToken);

    private static RiseArguments Of(StreamingProvider provider) => With("provider", provider, Json.StreamingProvider);

    private static RiseArguments Named(string title, string artist) => With("title", title).Add("artist", artist);

    private static RiseArguments At(string path) => With("path", path);
}
