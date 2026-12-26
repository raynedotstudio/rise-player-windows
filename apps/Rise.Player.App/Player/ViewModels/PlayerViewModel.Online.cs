using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.Library.Native;

namespace Rise.App.Player;

// Videos from a site such as YouTube: their qualities, preview pictures and how much has loaded.
public sealed partial class PlayerViewModel
{
    private string? onlinePath;
    private bool isLayoutOpen;

    /// <summary>The qualities the open video comes in, best first. Empty when there is nothing to choose.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseQuality))]
    [NotifyPropertyChangedFor(nameof(PlayingQuality))]
    [NotifyPropertyChangedFor(nameof(QualityText))]
    public partial IReadOnlyList<RiseQuality> Qualities { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayingQuality))]
    [NotifyPropertyChangedFor(nameof(QualityText))]
    private partial int PlayingTrack { get; set; }

    /// <summary>Whether the app picks the quality.</summary>
    [ObservableProperty] public partial bool IsQualityAutomatic { get; private set; } = true;

    /// <summary>Small pictures of the open video, to look for a place with.</summary>
    [ObservableProperty] public partial RisePreview? Preview { get; private set; }

    /// <summary>How far the open stream has loaded, from 0 to 1.</summary>
    [ObservableProperty] public partial double LoadedFraction { get; private set; }

    public bool CanChooseQuality => Qualities.Count > 1;

    public RiseQuality? PlayingQuality => Qualities.FirstOrDefault(quality => quality.Track == PlayingTrack);

    /// <summary>Short enough for a button, such as "1080p".</summary>
    public string QualityText => PlayingQuality is { } playing ? playing.Lines.ToString(CultureInfo.InvariantCulture) + "p" : "";

    /// <summary>Plays the open video in another quality, from where it is. Null leaves the choice to the app.</summary>
    public void SelectQuality(RiseQuality? quality)
    {
        if (playback is not MpvPlaybackService mpv) return;
        Guard(() => mpv.ChooseQuality(quality));
        RefreshOnline(isDue: true);
    }

    private void RefreshOnline(bool isDue)
    {
        var media = Properties;
        var online = media is { IsStream: true, IsVideo: true } ? playback as MpvPlaybackService : null;
        if (media?.Path != onlinePath)
        {
            onlinePath = media?.Path;
            isLayoutOpen = false;
            Qualities = [];
            Preview = null;
            LoadedFraction = 0;
            isDue = true;
        }
        if (online is null) return;
        LoadedFraction = Duration > 1 && MpvValues.ParsePositive(ReadOptionalProperty(online, "demuxer-cache-time")) is var loaded and > 0
            ? Math.Clamp(loaded * 1000 / Duration, 0, 1) : 0;
        if (!isDue && !isLayoutOpen) return;
        var offer = online.Online;
        IsQualityAutomatic = online.IsQualityAutomatic;
        PlayingTrack = offer?.Playing ?? 0;
        if (offer is null) return;
        if (!Qualities.SequenceEqual(offer.Qualities)) Qualities = offer.Qualities;
        // The pictures do not change while a video is open.
        Preview ??= offer.Preview;
        // The layout has come in with the first picture.
        if (isLayoutOpen && MpvPlaybackService.LayoutOf(offer) is { } layout) Properties = media! with { SphereLayout = layout };
        isLayoutOpen = offer.IsLayoutOpen;
    }
}
