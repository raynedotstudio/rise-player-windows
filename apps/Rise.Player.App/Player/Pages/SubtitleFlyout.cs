using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Services;
using Rise.Library.Native;
using static Rise.App.Player.TrackFlyoutControls;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// The subtitles flyout: subtitle tracks (system language first, then "More languages"), the audio tracks below,
// and sub-pages for timing offsets and loading external files. Pages slide in from the right.
internal sealed class SubtitleFlyout
{
    // mpv's value for "no track selected"; the Off row uses it.
    private const string NoTrack = "no";

    private readonly PlayerViewModel model;
    private readonly Flyout flyout;

    private readonly StackPanel subtitlePage = new() { Spacing = 4 };
    private readonly StackPanel audioList = new() { Spacing = 2 };
    private readonly StackPanel mainPanel;
    private readonly Frame frame;
    private object? lastSubtitleSource;
    private object? lastAudioSource;

    // The last non-system language picked from "More languages" stays on the main page.
    private PlaybackTrack? lastChosenOtherSubtitle;

    internal SubtitleFlyout(PlayerViewModel model, Flyout flyout)
    {
        this.model = model;
        this.flyout = flyout;

        mainPanel = new StackPanel { Spacing = 4 };
        mainPanel.Children.Add(subtitlePage);
        mainPanel.Children.Add(audioList);
        frame = new Frame { Content = mainPanel };

        flyout.Content = new Grid { MinWidth = 260, MaxWidth = 340, Children = { frame } };
        flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            Setters =
            {
                new Setter(FlyoutPresenter.PaddingProperty, new Thickness(6)),
                new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8))
            }
        };
        Rebuild();
    }

    // Rebuilds only the sections whose track lists have changed since the last call.
    internal void Refresh()
    {
        if (!ReferenceEquals(lastSubtitleSource, model.SubtitleTracks)) RebuildSubtitles();
        if (!ReferenceEquals(lastAudioSource, model.AudioTracks)) RebuildAudio();
    }

    private void Rebuild()
    {
        RebuildSubtitles();
        RebuildAudio();
    }

    private void RebuildSubtitles()
    {
        lastSubtitleSource = model.SubtitleTracks;
        subtitlePage.Children.Clear();
        frame.Content = mainPanel;
        var tracks = model.SubtitleTracks;

        var primary = PrimaryLanguageCode();
        var preferred = tracks.Where(t => IsPrimaryLanguage(t, primary)).ToList();
        var others = tracks.Where(t => !IsPrimaryLanguage(t, primary)).ToList();
        var mainShown = preferred.ToList();
        if (lastChosenOtherSubtitle is { } chosen && others.Any(t => t.Id == chosen.Id))
            mainShown.Add(others.First(t => t.Id == chosen.Id));
        var moreShown = others.Where(t => mainShown.All(m => m.Id != t.Id)).ToList();

        subtitlePage.Children.Add(Heading(Strings.Get("Menu_Subtitles.Text")));
        subtitlePage.Children.Add(SubtitleList(tracks, mainShown, includeOff: true, onPick: null));
        if (moreShown.Count > 0)
            subtitlePage.Children.Add(SubMenuRow(Strings.Get("Menu_Other_Languages.Text"),
                () => ShowMoreLanguagesPage(tracks, moreShown)));
        if (tracks.Count > 1)
            subtitlePage.Children.Add(SubMenuRow(Strings.Get("Menu_Secondary_Subtitles.Text"),
                () => ShowSecondarySubtitlesPage(tracks)));
        subtitlePage.Children.Add(SubMenuRow(Strings.Get("Menu_Subtitle_Options.Text"),
            () => ShowTimingPage(Strings.Get("Menu_Subtitle_Options.Text"), RiseTrackUse.Subtitles)));
        subtitlePage.Children.Add(SubMenuRow(Strings.Get("Menu_Load_Subtitle.Text"), () =>
        {
            model.LoadExternalSubtitleCommand.Execute(null);
            flyout.Hide();
        }));
    }

    // Audio tracks sit below subtitles in the same flyout; there is no "Off" entry.
    private void RebuildAudio()
    {
        lastAudioSource = model.AudioTracks;
        audioList.Children.Clear();
        var tracks = model.AudioTracks;
        if (tracks.Count == 0) return;

        // The only separator in the flyout: between the subtitles and audio sections.
        audioList.Children.Add(new MenuFlyoutSeparator());
        audioList.Children.Add(Heading(Strings.Get("Menu_Audio_Tracks.Text")));

        var selected = tracks.FirstOrDefault(t => t.IsSelected);
        audioList.Children.Add(TrackList(tracks.Select(t => Item(t.Label, TrackId(t))), selected == null ? null : TrackId(selected),
            parameter =>
            {
                model.SelectAudioTrackCommand.Execute(parameter);
                flyout.Hide();
            }));

        audioList.Children.Add(SubMenuRow(Strings.Get("Menu_Audio_Track_Options.Text"),
            () => ShowTimingPage(Strings.Get("Menu_Audio_Track_Options.Text"), RiseTrackUse.Audio)));
        audioList.Children.Add(SubMenuRow(Strings.Get("Menu_Load_Audio.Text"), () =>
        {
            model.LoadExternalAudioCommand.Execute(null);
            flyout.Hide();
        }));
    }

    // Subtitle list: choosing an item applies it and closes the flyout.
    private ListView SubtitleList(IReadOnlyList<PlaybackTrack> all, IReadOnlyList<PlaybackTrack> shown, bool includeOff, Action<PlaybackTrack>? onPick)
    {
        var items = new List<ListViewItem>();
        if (includeOff) items.Add(Item(Strings.Get("Menu_Off.Text"), NoTrack));
        items.AddRange(shown.Select(t => Item(t.Label, TrackId(t))));

        var selectedTag = all.FirstOrDefault(t => t.IsSelected) is { } selected ? TrackId(selected) : NoTrack;
        return TrackList(items, selectedTag, parameter =>
        {
            if (onPick != null && parameter != NoTrack)
                onPick(shown.First(t => TrackId(t) == parameter));
            model.SelectSubtitleTrackCommand.Execute(parameter);
            flyout.Hide();
        });
    }

    // Timing offset page for subtitles or audio; the slider is in seconds and writes straight to mpv.
    private void ShowTimingPage(string title, RiseTrackUse track)
    {
        var page = new Page();
        var offset = model.ReadTrackDelay(track);
        var readout = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        void UpdateReadout(double seconds) => readout.Text = Strings.Format("Menu_Timing_Ms.Text", Math.Round(seconds * 1000).ToString("0", CultureInfo.InvariantCulture));

        var slider = new Slider { Minimum = -3, Maximum = 3, StepFrequency = 0.05, Value = offset, TickFrequency = 1 };
        var minus = IconButton("\uE949");
        var plus = IconButton("\uE948");
        const double nudge = 0.05;
        minus.Click += (_, _) => slider.Value = Math.Max(slider.Minimum, slider.Value - nudge);
        plus.Click += (_, _) => slider.Value = Math.Min(slider.Maximum, slider.Value + nudge);
        slider.ValueChanged += (_, args) =>
        {
            var rounded = Math.Round(args.NewValue, 3);
            UpdateReadout(rounded);
            if (Math.Abs(rounded - offset) > 0.0005) model.WriteTrackDelay(track, rounded);
        };
        UpdateReadout(offset);

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(minus, 0);
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(plus, 2);
        row.Children.Add(minus);
        row.Children.Add(slider);
        row.Children.Add(plus);

        page.Content = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(4, 0, 4, 8),
            Children =
            {
                SecondaryPageHeader(title, ShowMainPage),
                SectionHeading(Strings.Get("Menu_Timing_Offset.Text")),
                row,
                readout
            }
        };
        Navigate(page);
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(12, 4, 12, 4)
    };

    // Second subtitle track shown alongside the primary one; Off clears it.
    private void ShowSecondarySubtitlesPage(IReadOnlyList<PlaybackTrack> tracks)
    {
        var secondary = tracks.FirstOrDefault(t => t.IsSecondary);
        var items = new List<ListViewItem> { Item(Strings.Get("Menu_Off.Text"), NoTrack) };
        items.AddRange(tracks.Where(t => !t.IsSelected).Select(t => Item(t.Label, TrackId(t))));
        var list = TrackList(items, secondary == null ? NoTrack : TrackId(secondary), parameter =>
        {
            model.SelectSecondarySubtitleTrackCommand.Execute(parameter);
            flyout.Hide();
        });
        var page = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(4, 0, 4, 8),
            Children =
            {
                SecondaryPageHeader(Strings.Get("Menu_Secondary_Subtitles.Text"), ShowMainPage),
                list
            }
        };
        Navigate(page);
    }

    // Shows the non-system languages in a sub-page.
    private void ShowMoreLanguagesPage(IReadOnlyList<PlaybackTrack> tracks, IReadOnlyList<PlaybackTrack> others)
    {
        var list = SubtitleList(tracks, others, includeOff: false, onPick: track => lastChosenOtherSubtitle = track);
        var page = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(4, 0, 4, 8),
            Children =
            {
                SecondaryPageHeader(Strings.Get("Menu_Other_Languages.Text"), ShowMainPage),
                list
            }
        };
        Navigate(page);
    }

    private void ShowMainPage() => Navigate(mainPanel);

    // Slides the new content in from the right.
    private void Navigate(UIElement target)
    {
        if (ReferenceEquals(frame.Content, target)) return;
        var transform = new TranslateTransform();
        target.RenderTransform = transform;
        frame.Content = target;
        var animation = new DoubleAnimation
        {
            From = 60,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "X");
        var slide = new Storyboard();
        slide.Children.Add(animation);
        slide.Play();
    }

    // Two-letter language of the Windows display language, e.g. "en" or "es".
    private static string PrimaryLanguageCode() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    private static bool IsPrimaryLanguage(PlaybackTrack track, string primary)
    {
        var language = track.Language?.Trim() ?? "";
        return language.Length > 0
            && language.StartsWith(primary, StringComparison.OrdinalIgnoreCase)
            && (language.Length == primary.Length || language[primary.Length] is '-' or '_');
    }
}
