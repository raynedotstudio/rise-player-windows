using System;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>The media keys, what Windows shows of the song that plays, and the buttons on the taskbar.</summary>
public sealed class WindowsMediaControls : IDisposable
{
    public event EventHandler<TransportCommand>? CommandRequested;

    private readonly TaskbarThumbnailToolbar? thumbnailToolbar;

    public WindowsMediaControls(IntPtr windowHandle)
    {
        try { thumbnailToolbar = new TaskbarThumbnailToolbar(windowHandle, c => CommandRequested?.Invoke(this, c)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Thumbnail toolbar init failed: {ex}"); }

        RiseDesktop.OpenKeys();
        RiseDesktop.KeyPressed += OnKeyPressed;
    }

    private void OnKeyPressed(DesktopKey key)
    {
        TransportCommand? command = key switch
        {
            DesktopKey.Play => TransportCommand.Play,
            DesktopKey.Pause => TransportCommand.Pause,
            DesktopKey.Stop => TransportCommand.Stop,
            DesktopKey.Next => TransportCommand.Next,
            DesktopKey.Previous => TransportCommand.Previous,
            // Windows has a key for each of the two, and never sends this.
            _ => null
        };
        if (command is { } c) CommandRequested?.Invoke(this, c);
    }

    public void SetPlaybackStatus(bool isPlaying, bool hasMedia)
    {
        RiseDesktop.ShowState(!hasMedia ? DesktopPlayState.Stopped : isPlaying ? DesktopPlayState.Playing : DesktopPlayState.Paused);
        thumbnailToolbar?.SetPlaying(isPlaying && hasMedia, hasMedia);
    }

    public void SetMetadata(string title, string artist, string album, byte[]? albumArt, bool isStream) =>
        RiseDesktop.ShowSong(new DesktopSong(title ?? "", artist ?? "", album ?? ""), albumArt);

    public void Dispose()
    {
        thumbnailToolbar?.Dispose();
        RiseDesktop.KeyPressed -= OnKeyPressed;
        RiseDesktop.CloseKeys();
    }
}
