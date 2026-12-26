using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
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

    // Whether mpv draws the subtitles. It only does for pictures, since the app draws text itself.
    private bool mpvDrawsSubtitles;

    // The menu, the film and each extra have their own length, chapters and tracks.
    private void RefreshDisc()
    {
        var now = Properties?.IsVideo == true ? (playback as MpvPlaybackService)?.Disc : null;
        if (Equals(Disc, now)) return;
        Disc = now;
        chaptersLoaded = false;
        ChapterPositions = [];
        Chapters = [];
        CurrentChapter = null;
        lastSlowRefresh = 0;
    }

    private void ChooseSubtitleRenderer(IAdvancedPlaybackService service)
    {
        // The buttons of a disc's menu light up through its subtitles.
        var byMpv = IsDiscMenuOpen || SubtitleTracks.Any(track => track is { IsSelected: true, IsPicture: true });
        if (byMpv == mpvDrawsSubtitles) return;
        service.WriteProperty("sub-visibility", MpvValues.ToFlag(byMpv));
        mpvDrawsSubtitles = byMpv;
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
