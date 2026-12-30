using System;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Between the album art and the visualiser, when it is turned on or off and as the music is paused or goes on. The cover
// flies from its big place to the small card or back, while the visualiser fades in or out behind it.
//
// One number says how far it all is, from 0 for the album art to 1 for the visualiser. It follows a spring, so that it starts
// and ends gently and keeps its pace when it is turned back on its way. All that moves depends on that number alone.
public sealed partial class PlayerPage
{
    // How stiff the spring is, and when it is as good as still.
    private const double Stiffness = 19;
    private static readonly TimeSpan ModeChangeTakes = TimeSpan.FromMilliseconds(480);
    private const int ModeChangeSteps = 30;
    // About half of the way, when neither look is clearly there yet.
    private static readonly TimeSpan ThemeChanges = TimeSpan.FromMilliseconds(90);

    private Storyboard? modeChange;
    private DispatcherQueueTimer? themeChange;
    private long modeChangeStarted;
    private (double At, double Pace, double To) modeChangeFrom;
    // Both are shown meanwhile.
    private bool isModeChanging;
    private bool isModeChangeDue;
    // What is on the page, or is on its way there.
    private bool showsVisualiser;
    // How strong the tint of the window is with the album art, and whether it has to be looked at again.
    private double tintRests;
    private bool isTintDue;
    // Whether the page has the visualiser's theme, while it changes.
    private bool looksDark;

    private bool LooksDark => isModeChanging ? looksDark : ViewModel.IsVisualising;

    // The view model has changed, but the page has not been told of it all yet. What it is told next leaves both there.
    private void PrepareModeChange()
    {
        if (ViewModel.IsVisualising == showsVisualiser) return;
        isModeChangeDue = ViewModel.IsMusic && compactOverlay is null && isOnScreen && IsLoaded && Motion.IsOn;
        if (!isModeChangeDue)
        {
            FinishModeChange();
            return;
        }
        if (isModeChanging) return;
        looksDark = showsVisualiser;
        artworkTintStoryboard?.Stop();
        tintRests = ArtworkTintLayer.Opacity;
        modeChangeFrom = (showsVisualiser ? 1 : 0, 0, showsVisualiser ? 1 : 0);
        modeChangeStarted = Stopwatch.GetTimestamp();
        isModeChanging = true;
    }

    private void ChangeMode()
    {
        showsVisualiser = ViewModel.IsVisualising;
        ShowPanelMaterial();
        FollowPanels();
        if (!isModeChangeDue) return;
        isModeChangeDue = false;

        LoadVisualiser();
        // A song that has only just started may still be moving into its place.
        if (centerTransitionStoryboard is not null) ResetCenterVisual();
        var card = EnsureCompactTrackCard();
        MusicNowPlaying.Visibility = VideoArea.Visibility = card.Visibility = Visibility.Visible;
        if (Visualiser is not null) Visualiser.Visibility = (!hasMedia).ToVisibility();
        if (MediaVisualiser is not null) MediaVisualiser.Visibility = hasMedia.ToVisibility();
        UpdatePanelBackgrounds();
        UpdateControls();
        UpdateVideoBounds();
        UpdateMusicNowPlayingShift();
        WindowLayout.UpdateLayout();

        var hasCover = ViewModel.AlbumArtVisibility == Visibility.Visible && MusicCover.ActualWidth > 0 && CompactArtworkFrame.ActualWidth > 0;
        var (x, y, scale) = hasCover ? WayToCard() : (0, 0, 1);

        var (at, pace) = ModeChangeNow();
        modeChange?.Stop();
        modeChangeFrom = (at, pace, showsVisualiser ? 1 : 0);
        var board = new Storyboard();
        Move(board, MusicCoverFlight, nameof(CompositeTransform.TranslateX), way => x * way);
        Move(board, MusicCoverFlight, nameof(CompositeTransform.TranslateY), way => y * way);
        Move(board, MusicCoverFlight, nameof(CompositeTransform.ScaleX), way => 1 + ((scale - 1) * way));
        Move(board, MusicCoverFlight, nameof(CompositeTransform.ScaleY), way => 1 + ((scale - 1) * way));
        Move(board, VideoArea, nameof(Opacity), way => Part(way, 0, 0.9));
        // The tint comes and goes above the visualiser. Below, it would only show once that is as good as gone.
        Canvas.SetZIndex(VideoArea, -1);
        Move(board, ArtworkTintLayer, nameof(Opacity), way => tintRests * (1 - Part(way, 0, 0.9)));
        Move(board, card, nameof(Opacity), way => Part(way, 0.4, 0.95));
        Move(board, MusicInfoPanel, nameof(Opacity), way => 1 - Part(way, 0, 0.45));
        Move(board, MusicGlow, nameof(Opacity), way => 1 - Part(way, 0, 0.5));
        if (hasCover)
        {
            // The big cover does the flying. The card's own takes over right where that lands.
            Move(board, CompactArtworkFrame, nameof(Opacity), way => Part(way, 0.98, 0.99));
            Move(board, MusicCover, nameof(Opacity), way => 1 - Part(way, 0.99, 0.998));
        }
        board.Completed += (_, _) => { if (modeChange == board) FinishModeChange(); };
        modeChange = board;
        modeChangeStarted = Stopwatch.GetTimestamp();
        board.Play();

        if (themeChange is null)
        {
            themeChange = DispatcherQueue.CreateTimer();
            themeChange.Interval = ThemeChanges;
            themeChange.IsRepeating = false;
            themeChange.Tick += (_, _) =>
            {
                looksDark = showsVisualiser;
                UpdateRootTheme();
                UpdatePanelBackgrounds();
            };
        }
        themeChange.Start();
    }

    // Where it is by now, and how fast it goes there.
    private (double At, double Pace) ModeChangeNow() => modeChange is null
        ? (modeChangeFrom.At, modeChangeFrom.Pace)
        : ModeChangeAfter(Stopwatch.GetElapsedTime(modeChangeStarted));

    // A spring that does not swing past its end.
    private (double At, double Pace) ModeChangeAfter(TimeSpan time)
    {
        if (time >= ModeChangeTakes) return (modeChangeFrom.To, 0);
        var seconds = time.TotalSeconds;
        var left = modeChangeFrom.At - modeChangeFrom.To;
        var push = modeChangeFrom.Pace + (Stiffness * left);
        var calm = Math.Exp(-Stiffness * seconds);
        var away = left + (push * seconds);
        return (Math.Clamp(modeChangeFrom.To + (away * calm), 0, 1), (push - (Stiffness * away)) * calm);
    }

    // How much of a part of the way is done.
    private static double Part(double way, double from, double to) => Math.Clamp((way - from) / (to - from), 0, 1);

    private void Move(Storyboard board, DependencyObject target, string property, Func<double, double> along)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        for (var step = 0; step <= ModeChangeSteps; step++)
        {
            var time = ModeChangeTakes * step / ModeChangeSteps;
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(time), Value = along(ModeChangeAfter(time).At) });
        }
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
        // It stays there until all of it ends, and what it leaves behind is hidden in one go.
        var end = along(modeChangeFrom.To);
        if (target is UIElement element) element.Opacity = end;
        else if (property == nameof(CompositeTransform.TranslateX)) MusicCoverFlight.TranslateX = end;
        else if (property == nameof(CompositeTransform.TranslateY)) MusicCoverFlight.TranslateY = end;
        else if (property == nameof(CompositeTransform.ScaleX)) MusicCoverFlight.ScaleX = end;
        else MusicCoverFlight.ScaleY = end;
    }

    // How far the big cover is from its place in the card, and how much larger it is.
    private (double X, double Y, double Scale) WayToCard()
    {
        // Measured from what the cover lies in, as the cover itself may be on its way.
        var at = MusicCover.ActualOffset;
        var big = new Windows.Foundation.Point(at.X + MusicCover.ActualWidth / 2, at.Y + MusicCover.ActualHeight / 2);
        var small = CompactArtworkFrame.TransformToVisual(MusicNowPlaying)
            .TransformPoint(new Windows.Foundation.Point(CompactArtworkFrame.ActualWidth / 2, CompactArtworkFrame.ActualHeight / 2));
        // A paused song has a smaller cover.
        return (small.X - big.X, small.Y - big.Y, CompactArtworkFrame.ActualWidth / (MusicCover.ActualWidth * RestingArtworkScale));
    }

    private void FinishModeChange()
    {
        if (!isModeChanging) return;
        isModeChanging = isModeChangeDue = false;
        themeChange?.Stop();
        modeChange?.Stop();
        modeChange = null;

        MusicNowPlaying.Visibility = FullArtwork(ViewModel.ArtworkVisibility, ViewModel.IsCompactOverlay);
        VideoArea.Visibility = ViewModel.VideoVisibility;
        if (Visualiser is not null) Visualiser.Visibility = ViewModel.VisualiserVisibility;
        if (MediaVisualiser is not null) MediaVisualiser.Visibility = ViewModel.MediaVisualiserVisibility;
        if (CompactTrackCard is not null)
        {
            CompactTrackCard.Visibility = (ViewModel.IsVisualising && compactOverlay is null && !ViewModel.IsCompactOverlay).ToVisibility();
            CompactTrackCard.Opacity = CompactArtworkFrame.Opacity = 1;
        }
        Canvas.SetZIndex(VideoArea, 0);
        ArtworkTintLayer.Opacity = tintRests;
        MusicCoverFlight.TranslateX = MusicCoverFlight.TranslateY = 0;
        MusicCoverFlight.ScaleX = MusicCoverFlight.ScaleY = 1;
        VideoArea.Opacity = MusicCover.Opacity = MusicInfoPanel.Opacity = MusicGlow.Opacity = 1;
        UpdateRootTheme();
        UpdatePanelBackgrounds();
        UpdateVideoBounds();
        if (isTintDue) ShowArtworkTint();
        FollowPanels();
    }
}
