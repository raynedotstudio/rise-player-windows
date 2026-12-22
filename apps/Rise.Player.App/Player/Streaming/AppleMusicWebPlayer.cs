using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Rise.App.Player;

/// <summary>
/// The Apple Music web player as the playback engine sees it: typed commands in, bridge messages out.
/// </summary>
internal interface IAppleMusicWebPlayer : IDisposable
{
    event EventHandler<AppleMusicBridgeMessage>? MessageReceived;

    /// <summary>Starts the player page, or loads it again after a new sign-in or when the page was not signed in.</summary>
    Task StartAsync(bool reload);

    /// <summary>Closes the player if <paramref name="mayRelease"/> still agrees; it starts again when next needed.</summary>
    Task ReleaseAsync(Func<bool> mayRelease);

    /// <summary>Gets the first song started quickly by silently playing, then pausing, the most recently played song.</summary>
    Task WarmUpAsync();

    /// <summary>Queues and starts a song, or a radio station that keeps choosing songs.</summary>
    Task LoadAsync(string requestId, AppleMusicItemKind kind, string id);
    Task PlayAsync();
    Task PauseAsync();
    /// <summary>Moves a station on to its next song.</summary>
    Task SkipAsync();
    Task StopAsync();
    Task SeekAsync(TimeSpan position);
    Task SetVolumeAsync(double volume);
    /// <summary>How long songs fade in and out; 0 turns that off.</summary>
    Task SetCrossfadeAsync(int seconds);
}

/// <summary>
/// Runs Apple's own MusicKit player out of sight and drives it through AppleMusicBridge.js. Normally MusicKit is loaded
/// by itself into a nearly empty page of music.apple.com (the light page), with the saved sign-in. Apple's full web app,
/// which takes far more memory, is opened only to renew that sign-in or when the light page does not work.
/// </summary>
internal sealed class AppleMusicWebPlayer(Panel container) : BridgedWebPlayer<AppleMusicBridgeMessage>(container), IAppleMusicWebPlayer
{
    protected override string ServiceName => "Apple Music";
    protected override string BridgeResourceName => "Rise.AppleMusicBridge.js";
    protected override string BridgeObject => "__riseAppleMusic";
    protected override string PageHost => "music.apple.com";

    // A text file on Apple's site: MusicKit needs the site's origin and cookies, not its web app.
    private const string LightPageUrl = "https://music.apple.com/robots.txt";

    // The web app hands out developer tokens that last weeks. It is opened again a while before the saved one runs out.
    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(7);

    // The sign-in the light page was last started with; null while the web app is open.
    private StreamingSession? lightSession;

    // A sign-in the light page did not work with. The web app is used until there is another.
    private StreamingSession? rejectedSession;

    protected override string StartUrl()
    {
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        lightSession = AppleMusicApi.IsUsable(session) && session != rejectedSession
            && !AppleMusicDeveloperToken.ExpiresWithin(session.AccessToken, RenewBefore, DateTimeOffset.UtcNow)
                ? session
                : null;
        // Any page of the web app has the player. The search page has the least else on it.
        return lightSession is not null
            ? LightPageUrl
            : string.Format(CultureInfo.InvariantCulture, "https://music.apple.com/{0}/search", AppleMusicApi.StorefrontOf(session));
    }

    protected override void Restart(CoreWebView2 core)
    {
        // Asked to start again with the same sign-in, the light page has failed with it.
        if (lightSession is not null && lightSession == StreamingSessionStore.Load(StreamingProvider.AppleMusic))
            rejectedSession = lightSession;
        core.Navigate(StartUrl());
    }

    protected override Task OnPageLoadedAsync(CoreWebView2 core) =>
        lightSession is { } session && core.Source == LightPageUrl
            ? CallAsync($"configure({Quote(session.AccessToken)}, {Quote(session.SecondaryToken!)})")
            : Task.CompletedTask;

    protected override bool TryParse(string json, [NotNullWhen(true)] out AppleMusicBridgeMessage? message) =>
        AppleMusicBridgeMessage.TryParse(json, out message);

    public Task WarmUpAsync() => CallAsync("warmUp()");
    public Task LoadAsync(string requestId, AppleMusicItemKind kind, string id) =>
        CallAsync($"load({Quote(requestId)}, {Quote(kind == AppleMusicItemKind.Station ? "station" : "song")}, {Quote(id)})");
    public Task PlayAsync() => CallAsync("play()");
    public Task PauseAsync() => CallAsync("pause()");
    public Task SkipAsync() => CallAsync("skip()");
    public Task StopAsync() => CallAsync("stop()");
    public Task SeekAsync(TimeSpan position) => CallAsync($"seek({Number(Math.Max(0, position.TotalSeconds))})");
    public Task SetVolumeAsync(double volume) => CallAsync($"setVolume({Number(Math.Clamp(volume, 0, 1))})");
    public Task SetCrossfadeAsync(int seconds) => CallAsync($"setCrossfade({Number(Math.Max(0, seconds))})");
}
