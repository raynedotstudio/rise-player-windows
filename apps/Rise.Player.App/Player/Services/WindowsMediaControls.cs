using System;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>The media keys, what Windows shows of the song that plays, and the buttons on the taskbar.</summary>
public sealed class WindowsMediaControls : IDisposable
{
    public event EventHandler<TransportCommand>? CommandRequested;

    private readonly IntPtr window;

    public WindowsMediaControls(IntPtr windowHandle)
    {
        window = windowHandle;
        RiseDesktop.ButtonPressed += OnButtonPressed;
        try
        {
            RiseDesktop.OpenTaskbar(window, new TaskbarLabels(
                Strings.Get("Ui_Previous.Text"), Strings.Get("Ui_Play.Text"), Strings.Get("Ui_Pause.Text"), Strings.Get("Ui_Next.Text")));
        }
        catch (RiseCoreException ex) { System.Diagnostics.Debug.WriteLine($"No buttons on the taskbar: {ex}"); }

        RiseDesktop.OpenKeys();
        RiseDesktop.KeyPressed += OnKeyPressed;
    }

    private void OnButtonPressed(nint pressedIn, DesktopKey key)
    {
        if (pressedIn == window) OnKeyPressed(key);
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
        RiseDesktop.ShowOnTaskbar(window, new TaskbarPlaying(isPlaying && hasMedia, hasMedia));
    }

    public void SetMetadata(string title, string artist, string album, byte[]? albumArt, bool isStream) =>
        RiseDesktop.ShowSong(new DesktopSong(title ?? "", artist ?? "", album ?? ""), albumArt);

    public void Dispose()
    {
        RiseDesktop.ButtonPressed -= OnButtonPressed;
        RiseDesktop.CloseTaskbar(window);
        RiseDesktop.KeyPressed -= OnKeyPressed;
        RiseDesktop.CloseKeys();
    }
}
