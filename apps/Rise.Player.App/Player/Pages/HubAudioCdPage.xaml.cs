using System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Stands in for an audio CD's album page until the disc has been read, and says so when there is none to show.
public sealed partial class HubAudioCdPage : UserControl
{
    private AudioCdDisc? disc;

    internal HubAudioCdPage()
    {
        InitializeComponent();
        AutomationProperties.SetName(ReadingRing, Strings.Get("PlaylistDetails_Loading.Text"));
        // The disc may have been read while another page was open.
        Loaded += (_, _) => ShowDisc();
    }

    /// <summary>Raised when the disc has been read and this page is on screen.</summary>
    internal event EventHandler<AudioCdDisc>? DiscReady;

    internal void ShowReading()
    {
        disc = null;
        ReadingRing.IsActive = true;
        UnavailableView.IsOpen = false;
    }

    internal void ShowUnavailable(string message)
    {
        ReadingRing.IsActive = false;
        UnavailableView.Title = message;
        UnavailableView.IsOpen = true;
    }

    internal void SetDisc(AudioCdDisc read)
    {
        disc = read;
        if (IsLoaded) ShowDisc();
    }

    // The page cannot be replaced from inside its own Loaded event.
    private void ShowDisc() => DispatcherQueue.TryEnqueue(() =>
    {
        if (disc is not { } read || !IsLoaded) return;
        disc = null;
        DiscReady?.Invoke(this, read);
    });
}
