using System.Text.Json;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// The web view a streaming service's own player runs in, for a shell that opens it itself. Each call comes on any thread and must return at once: the
/// view does what it was asked later, on its own thread, in the order it was asked. A task ends when that is done.
/// </summary>
public interface IServiceWebView
{
    /// <summary>Opens the view at <paramref name="url"/>, with <paramref name="script"/> run in every page before the page's own.</summary>
    Task StartAsync(string url, string script);

    /// <summary>Goes to <paramref name="url"/>, also when the view is there already.</summary>
    Task GoAsync(string url);

    /// <param name="startsItem">Whether the script starts a song.</param>
    Task RunAsync(string script, bool startsItem);

    /// <summary>Closes the view and lets go of its memory.</summary>
    Task CloseAsync();
}

/// <summary>Why a service's player did not open an item.</summary>
public enum ServicePlayerProblem
{
    /// <summary>Not something this service's player plays.</summary>
    NotSupported,
    /// <summary>The web view could not be opened.</summary>
    NoView,
    /// <summary>The page took too long to get ready.</summary>
    NotStarted,
    /// <summary>The listener has to sign in again.</summary>
    SignIn,
    /// <summary>The item took too long to start.</summary>
    TooSlow,
    /// <summary>The station would not play, and nothing else can play it.</summary>
    StationFailed,
    /// <summary>The song would not play here; another source can play it.</summary>
    SongFailed,
    /// <summary>No song can play here, such as without Spotify Premium; another source can play it.</summary>
    Unavailable,
}

/// <summary>An item that was opened, or why it was not. <paramref name="Detail"/> is what the service said about that.</summary>
/// <param name="PlaysElsewhere">Whether another source can play it instead.</param>
public sealed record ServicePlayerOpened(string Title, string Artist, string Album, ServicePlayerProblem? Problem, string Detail, bool PlaysElsewhere = false);

/// <summary>The song a station is on. <paramref name="Path"/> is the station's place in the queue.</summary>
public sealed record StationSong(string Path, string Title, string Artist, string Album, string? ArtworkUrl);

/// <summary>What stopped a song that was playing.</summary>
/// <param name="IsPreview">The service only played a clip of the song.</param>
public sealed record ServicePlayerStop(bool IsPreview, string Detail);

internal sealed record PlayerOrderDto(StreamingProvider Provider, string Kind, string? Url, string? Script, bool StartsItem);
internal sealed record PlayerEventDto(StreamingProvider Provider, string Kind, string? Detail, StationSong? Song, bool IsElsewhere = false);
internal sealed record PlayerSettingsDto(int? Volume = null, bool? IsMuted = null, int? CrossfadeSeconds = null, bool? SmartVolume = null,
    int? Speed = null, bool? KeepsPitch = null);

/// <summary>
/// A streaming service's own player. When its page is opened, reloaded and closed, who is signed in to it, and where
/// its song is, is decided in the shared core; as is its web view unless the app gives it one. Get it from
/// <see cref="StreamingClient.OpenPlayer"/>. Its calls may be made from any thread, and its events come on any.
/// </summary>
public sealed class ServicePlayer : IDisposable
{
    private readonly RiseClient client;
    private readonly StreamingProvider provider;
    private readonly IServiceWebView? view;

    internal ServicePlayer(RiseClient client, StreamingProvider provider, IServiceWebView? view)
    {
        this.client = client;
        this.provider = provider;
        this.view = view;
        if (view is not null) client.PlayerOrdered += OnOrder;
        client.PlayerHappened += OnEvent;
        Attach(true);
    }

    public event EventHandler? Completed;
    public event EventHandler<ServicePlayerStop>? Stopped;
    public event EventHandler<StationSong>? StationSongChanged;

    public RiseWebState State => client.PlayerState((int)provider);

    /// <summary>The song the open station is on; null when none is open.</summary>
    public StationSong? StationSong => client.Call("player.stationSong", Mine(), Json.StationSong);

    /// <summary>Has Windows get ready for the first song. Unlike <see cref="WarmUp"/>, this opens no player.</summary>
    public void Ready() => Do("player.ready", Mine());

    /// <summary>Opens the page in the background when the listener is signed in, so the first song starts quickly.</summary>
    public void WarmUp() => Do("player.warmUp", Mine());

    /// <summary>Opens an item and starts it. The task only fails when the client is closed.</summary>
    public async Task<ServicePlayerOpened> OpenAsync(string path) =>
        (await client.AskAsync("player.open", With("path", path), Json.ServicePlayerOpened).ConfigureAwait(false))!;

    /// <summary>Has the player look up the song that plays next, so that it starts sooner.</summary>
    public void Prepare(string path) => Do("player.prepare", With("path", path));

    public void Toggle() => Do("player.toggle", Mine());

    /// <summary>
    /// Whether what comes next is up to another of Spotify's apps, which put the song on. <see cref="Skip"/> goes on in that.
    /// </summary>
    public bool FollowsOtherApp => provider == StreamingProvider.Spotify && client.Call("spotify.followsOtherApp", null, Json.Boolean);

    /// <summary>Moves a station on to its next song.</summary>
    public void Skip() => Do("player.skip", Mine());

    public void Stop() => Do("player.stop", Mine());

    public void Seek(long milliseconds) => Do("player.seek", Mine().Add("position", milliseconds));

    /// <param name="percent">Above 100 is as loud as 100: a web player has no boost.</param>
    public void SetVolume(int percent, bool isMuted) => SetUp(new(Volume: percent, IsMuted: isMuted));

    /// <summary>How long songs fade in and out; 0 turns that off.</summary>
    public void SetCrossfade(int seconds) => SetUp(new(CrossfadeSeconds: Math.Max(0, seconds)));

    /// <summary>Whether songs louder than most are turned down.</summary>
    public void SetSmartVolume(bool isOn) => SetUp(new(SmartVolume: isOn));

    /// <summary>Only Apple's player can play a song faster or slower. It does so without changing the pitch, unless told to.</summary>
    public void SetSpeed(double speed, bool keepsPitch) => SetUp(new(Speed: (int)Math.Round(speed * 100), KeepsPitch: keepsPitch));

    /// <summary>For the view: a page has loaded.</summary>
    public void PageLoaded(string url) => Do("player.pageLoaded", Mine().Add("url", url));

    /// <summary>For the view: the page broke down or could not be loaded. The core has it closed, and a song goes on in a new one.</summary>
    public void PageLost(string why) => Do("player.pageLost", Mine().Add("why", why));

    /// <summary>For the view: the page at <paramref name="source"/> posted a message.</summary>
    public void PageSaid(string source, string messageJson)
    {
        using var message = JsonDocument.Parse(messageJson);
        Do("player.message", Mine().Add("source", source).Add("message", message.RootElement, Json.JsonElement));
    }

    public void Dispose()
    {
        Attach(false);
        client.PlayerOrdered -= OnOrder;
        client.PlayerHappened -= OnEvent;
    }

    private Task? OnOrder(string json)
    {
        var order = JsonSerializer.Deserialize(json, Json.PlayerOrderDto)!;
        if (order.Provider != provider) return null;
        return order.Kind switch
        {
            "start" => view!.StartAsync(order.Url!, order.Script!),
            "go" => view!.GoAsync(order.Url!),
            "run" => view!.RunAsync(order.Script!, order.StartsItem),
            "close" => view!.CloseAsync(),
            _ => null,
        };
    }

    private void OnEvent(string json)
    {
        var happened = JsonSerializer.Deserialize(json, Json.PlayerEventDto)!;
        if (happened.Provider != provider) return;
        switch (happened.Kind)
        {
            case "completed":
                Completed?.Invoke(this, EventArgs.Empty);
                break;
            case "failed" or "previewOnly":
                Stopped?.Invoke(this, new(happened.Kind == "previewOnly", happened.Detail ?? ""));
                break;
            case "nowPlaying" when happened.Song is { } song:
                StationSongChanged?.Invoke(this, song);
                break;
        }
    }

    private void Attach(bool isAttached) => Do("player.attach", Mine().Add("isAttached", isAttached));

    private void SetUp(PlayerSettingsDto settings) => Do("player.setUp", Mine().Add("settings", settings, Json.PlayerSettingsDto));

    private void Do(string method, RiseArguments arguments) => client.Call(method, arguments, Json.String);

    private RiseArguments Mine() => With("provider", provider, Json.StreamingProvider);
}
