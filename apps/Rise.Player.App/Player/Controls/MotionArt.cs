using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Plays the motion art of a page, in every place that shows the same video, from one decoder. It only runs while the
/// page is on screen: covered by now playing, the page keeps the last frame and nothing is decoded. All members are for
/// the UI thread.
/// </summary>
internal sealed class MotionArt
{
    // Spotify's videos are this tall. Apple's come in the size that was asked for.
    private const int MostPixels = 1280;

    private readonly FrameworkElement page;
    private readonly Dictionary<Border, Action<bool>> places = new();
    private readonly OnScreenWatcher onScreen;
    private ICoverVideo? video;
    private ImageSource? picture;
    private bool isInView = true;

    internal MotionArt(FrameworkElement page, OnScreenWatcher onScreen, Uri source)
    {
        this.page = page;
        Source = source;
        this.onScreen = onScreen;
        Update();
    }

    internal Uri Source { get; }

    internal bool IsUsed => places.Count > 0;

    /// <summary>
    /// Plays in <paramref name="place"/> too. <paramref name="show"/> is told true when there is a frame to see, and
    /// false when the still picture has to stand in again.
    /// </summary>
    internal void Add(Border place, Action<bool> show)
    {
        if (!places.TryAdd(place, show)) return;
        if (picture is not null) Show(place, show);
    }

    internal void Remove(Border place)
    {
        if (!places.Remove(place, out var show)) return;
        Hide(place, show);
        if (!IsUsed) Dispose();
    }

    /// <summary>Holds the frame while the page is scrolled past it, so decoding does not compete with scrolling.</summary>
    internal void SetInView(bool inView)
    {
        if (isInView == inView) return;
        isInView = inView;
        video?.SetPlaying(inView);
    }

    private void Dispose()
    {
        Stop();
        picture = null;
    }

    /// <summary>The page has come on screen or left it.</summary>
    internal void Update()
    {
        if (onScreen.IsOnScreen && PerformancePlan.Current.PlaysMotionArt)
        {
            if (video is null) Start(LoopingCover.CanPlay(Source));
            return;
        }
        Stop();
        // A page left behind lets go of the frame as well.
        if (!page.IsLoaded) HideAll();
    }

    private void Start(bool withOwnDecoder)
    {
        Stop();
        ICoverVideo started = withOwnDecoder ? new LoopingCover(Source) : new AnimatedCover(Source, MostPixels);
        started.Shown += () =>
        {
            if (started != video) return;
            picture = started.Picture;
            foreach (var (place, show) in places) Show(place, show);
        };
        started.Failed += error =>
        {
            if (started != video) return;
            if (withOwnDecoder)
            {
                AppLog.Append("render.log", $"Motion art needs the system's player: {error}");
                Start(withOwnDecoder: false);
                return;
            }
            AppLog.Append("render.log", $"Motion art failed: {error}");
            Stop();
            HideAll();
        };
        video = started;
        if (isInView) started.SetPlaying(true);
    }

    private void Stop()
    {
        video?.Dispose();
        video = null;
    }

    private void Show(Border place, Action<bool> show)
    {
        place.Background = new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
        show(true);
    }

    private void HideAll()
    {
        if (picture is null) return;
        picture = null;
        foreach (var (place, show) in places.ToArray()) Hide(place, show);
    }

    private static void Hide(Border place, Action<bool> show)
    {
        place.Background = null;
        show(false);
    }
}

/// <summary>The motion art of one page. Places that show the same video share it.</summary>
internal sealed class PageMotionArt
{
    private readonly FrameworkElement page;
    private readonly OnScreenWatcher onScreen;
    private readonly List<MotionArt> playing = [];

    /// <summary>
    /// Create this with the page. A video that is found while the page opens would be too late to hear that it has.
    /// </summary>
    internal PageMotionArt(FrameworkElement page)
    {
        this.page = page;
        onScreen = new OnScreenWatcher(page, () =>
        {
            foreach (var art in playing.ToArray()) art.Update();
        });
    }

    /// <summary>Plays <paramref name="source"/> in <paramref name="place"/>, instead of what played there before.</summary>
    internal void Play(Uri source, Border place, Action<bool> show)
    {
        var shared = playing.Find(art => art.Source == source);
        foreach (var other in playing.ToArray())
            if (other != shared) Remove(other, place);
        if (shared is null) playing.Add(shared = new MotionArt(page, onScreen, source));
        shared.Add(place, show);
    }

    /// <summary>Brings the still picture back to <paramref name="place"/>.</summary>
    internal void Stop(Border place)
    {
        foreach (var art in playing.ToArray()) Remove(art, place);
    }

    internal void SetInView(bool inView)
    {
        foreach (var art in playing) art.SetInView(inView);
    }

    private void Remove(MotionArt art, Border place)
    {
        art.Remove(place);
        if (!art.IsUsed) playing.Remove(art);
    }
}
