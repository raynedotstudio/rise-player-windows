using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

/// <summary>The Spotify web player as the playback engine sees it: typed commands in, bridge messages out.</summary>
internal interface ISpotifyWebPlayer : IDisposable
{
    event EventHandler<SpotifyBridgeMessage>? MessageReceived;

    /// <summary>Starts the player page, or reloads it so it picks up a session signed in since it loaded.</summary>
    Task StartAsync(bool reload);

    /// <summary>Closes the player if <paramref name="mayRelease"/> still agrees; it starts again when next needed.</summary>
    Task ReleaseAsync(Func<bool> mayRelease);

    /// <summary>Starts a track on the page's own player.</summary>
    Task LoadAsync(string requestId, string trackId);
    Task PlayAsync();
    Task PauseAsync();
    Task StopAsync();
    Task SeekAsync(TimeSpan position);
    Task SetVolumeAsync(double volume);
}

/// <summary>
/// Runs open.spotify.com out of sight and drives Spotify's own web player through SpotifyBridge.js. The page registers
/// itself with Spotify as a playback device and plays, and decrypts, each track itself.
/// </summary>
internal sealed class SpotifyWebPlayer(Panel container) : BridgedWebPlayer<SpotifyBridgeMessage>(container), ISpotifyWebPlayer
{
    protected override string ServiceName => "Spotify";
    protected override string BridgeResourceName => "Rise.SpotifyBridge.js";
    protected override string BridgeObject => "__riseSpotify";
    protected override string PageHost => "open.spotify.com";

    protected override string StartUrl() => "https://open.spotify.com/";

    protected override bool TryParse(string json, [NotNullWhen(true)] out SpotifyBridgeMessage? message) =>
        SpotifyBridgeMessage.TryParse(json, out message);

    public Task LoadAsync(string requestId, string trackId) => CallAsync($"load({Quote(requestId)}, {Quote(trackId)})");
    public Task PlayAsync() => CallAsync("play()");
    public Task PauseAsync() => CallAsync("pause()");
    public Task StopAsync() => CallAsync("stop()");
    public Task SeekAsync(TimeSpan position) => CallAsync($"seek({Number(Math.Max(0, position.TotalMilliseconds))})");
    public Task SetVolumeAsync(double volume) => CallAsync($"setVolume({Number(Math.Clamp(volume, 0, 1))})");
}
