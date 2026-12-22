using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

/// <summary>
/// The Apple Music web player as the playback engine sees it: typed commands in, bridge messages out.
/// </summary>
internal interface IAppleMusicWebPlayer : IDisposable
{
    event EventHandler<AppleMusicBridgeMessage>? MessageReceived;

    /// <summary>Starts the player page, or reloads it so it picks up a session signed in since it loaded.</summary>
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
}

/// <summary>
/// Runs music.apple.com out of sight and drives Apple's own MusicKit player through AppleMusicBridge.js.
/// </summary>
internal sealed class AppleMusicWebPlayer(Panel container) : BridgedWebPlayer<AppleMusicBridgeMessage>(container), IAppleMusicWebPlayer
{
    protected override string ServiceName => "Apple Music";
    protected override string BridgeResourceName => "Rise.AppleMusicBridge.js";
    protected override string BridgeObject => "__riseAppleMusic";
    protected override string PageHost => "music.apple.com";

    // Any page has the player. The search page has the least else on it.
    protected override string StartUrl() =>
        string.Format(CultureInfo.InvariantCulture, "https://music.apple.com/{0}/search",
            AppleMusicApi.StorefrontOf(StreamingSessionStore.Load(StreamingProvider.AppleMusic)));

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
}
