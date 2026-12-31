using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

// DVDs and Blu-rays: their titles, and the menu that keys and clicks go to while it is on screen.
public sealed partial class PlayerViewModel
{
    /// <summary>The video disc that is open. Null when something else is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscMenuOpen))]
    public partial RiseDisc? Disc { get; private set; }

    public bool IsDiscMenuOpen => Disc?.InMenu == true;

    /// <summary>The disc in a drive is being opened, which can take several seconds.</summary>
    [ObservableProperty]
    public partial bool IsOpeningVideoDisc { get; private set; }

    // The address of the disc in a drive, when there is one.
    private string? insertedVideoDisc;

    /// <summary>What is open is the disc in the drive.</summary>
    public bool IsInsertedVideoDiscOpen => HasMedia && insertedVideoDisc is not null && Properties?.Path == insertedVideoDisc;

    /// <summary>Lets go of the audio CD, or of the video disc, and opens its drive.</summary>
    public async Task EjectDiscAsync(bool isVideo)
    {
        if (disposed) return;
        if (!isVideo && isRipping)
        {
            ShowStatusNotice(Strings.Get("Disc_EjectRipping"));
            return;
        }
        try
        {
            var discs = await Task.Run(InsertedDiscs.Find);
            var drive = !isVideo ? discs.AudioCd : discs.Video is { } video ? DiscAddress.Read(video).Device : null;
            if (drive is not null)
            {
                await ClosePathsUnderRootAsync(drive);
                await Task.Run(() => InsertedDiscs.Eject(drive));
            }
            if (isVideo) HasDvd = HasBluRay = false;
            else HasAudioCd = false;
        }
        catch (RiseCoreException error)
        {
            ShowStatusNotice(Strings.Format("Disc_EjectFailed", error.Message));
        }
        await RefreshDiscAvailabilityAsync();
    }

    // The menu, the film and each extra have their own length, chapters and tracks.
    private void RefreshDisc()
    {
        var now = Properties?.IsVideo == true ? (playback as MpvPlaybackService)?.Disc : null;
        if (Equals(Disc, now)) return;
        Disc = now;
        queue.ShowOther();
        ChapterPositions = [];
        Chapters = [];
        CurrentChapter = null;
        queue.LookAgain();
    }

    public void PlayDiscTitle(int number) => WithDisc(player => player.PlayTitle(number));

    public void OpenDiscMenu() => WithDisc(player => player.OpenDiscMenu());

    /// <summary>Moves in the disc's menu, chooses in it (select) or leaves it (prev).</summary>
    public void PressInDiscMenu(string key) => WithDisc(player => player.PressInDiscMenu(key));

    /// <summary>Points at a place in the disc's menu, or clicks it. Both numbers go from 0 to 1 over the video.</summary>
    public void PointInDiscMenu(double x, double y, bool click) => WithDisc(player => player.PointInDiscMenu(x, y, click));

    private void WithDisc(Action<RisePlayer> action)
    {
        if (Disc is null || playback is not MpvPlaybackService mpv) return;
        Guard(() => mpv.WithDisc(action), Report);
        Refresh();
    }
}
