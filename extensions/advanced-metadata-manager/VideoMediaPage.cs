using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using static Rise.Amm.MediaText;

namespace Rise.Amm;

/// <summary>What is inside a video file. The player looks into it while the window is already open.</summary>
public sealed class VideoMediaPage : Page
{
    private readonly SongPropertiesViewModel vm;

    public VideoMediaPage(SongPropertiesViewModel vm)
    {
        this.vm = vm;
        Loaded += (_, _) => vm.PropertyChanged += OnChanged;
        Unloaded += (_, _) => vm.PropertyChanged -= OnChanged;
        Show();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.IsInspecting)) Show();
    }

    private void Show()
    {
        if (vm.IsInspecting)
        {
            Content = new ProgressRing { Width = 32, Height = 32, Margin = new Thickness(0, 96, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            return;
        }
        Content = PropertyForm.Cards(vm.Inspection is { } media ? CardsOf(media).ToArray() : [Overview(null)]);
    }

    private IEnumerable<UIElement?> CardsOf(MediaInspection media)
    {
        yield return Overview(media);
        for (var i = 0; i < media.Video.Count; i++) yield return VideoCard(media.Video[i], Numbered("Media_Video", i, media.Video.Count));
        for (var i = 0; i < media.Audio.Count; i++) yield return AudioCard(media.Audio[i], Numbered("Media_Audio", i, media.Audio.Count));
        if (media.Subtitles.Count > 0) yield return ListCard(ResourceStrings.Get("Details_Subtitles"), media.Subtitles.Select(SubtitleRow));
        if (media.Chapters.Count > 0) yield return ListCard(ResourceStrings.Get("Media_Chapters"), media.Chapters.Select(ChapterRow));
    }

    private static string Numbered(string key, int index, int count) =>
        count > 1 ? $"{ResourceStrings.Get(key)} {index + 1}" : ResourceStrings.Get(key);

    private Border? Overview(MediaInspection? media)
    {
        var duration = media is { DurationMs: > 0 } ? Time(media.DurationMs) : vm.DurationText;
        return PropertyForm.ValueCard(ResourceStrings.Get("Media_General"),
            (ResourceStrings.Get("Media_Container"), media?.Container ?? vm.Extension),
            (ResourceStrings.Get("Common_Duration"), duration),
            // Without the streams, all that is known of the picture is its size.
            (ResourceStrings.Get("Common_Resolution"), media is null ? vm.Resolution : ""),
            (ResourceStrings.Get("Media_Total_Bitrate"), media is { DurationMs: > 0 } ? Kbps((int)(vm.SizeInBytes * 8 / media.DurationMs)) : ""),
            (ResourceStrings.Get("Media_Projection"), media?.ProjectionText ?? ""),
            (ResourceStrings.Get("Media_Recorded"), media?.CreatedText ?? ""),
            (ResourceStrings.Get("Media_Encoder"), media?.Encoder ?? ""));
    }

    private static Border? VideoCard(VideoStream video, string title) => PropertyForm.ValueCard(title,
        (ResourceStrings.Get("Common_Title"), video.Title),
        (ResourceStrings.Get("Media_Language"), Language(video.Language)),
        (ResourceStrings.Get("Media_Codec"), video.Codec),
        (ResourceStrings.Get("Media_Profile"), video.Profile),
        (ResourceStrings.Get("Common_Resolution"), video.Width > 0 ? $"{video.Width} × {video.Height}" : ""),
        (ResourceStrings.Get("Media_Aspect"), video.Aspect),
        (ResourceStrings.Get("Media_Frame_Rate"), video.FramesPerSecond > 0 ? video.FramesPerSecond.ToString("0.###", CultureInfo.CurrentCulture) + " fps" : ""),
        (ResourceStrings.Get("Common_Bitrate"), Kbps(video.Kbps)),
        (ResourceStrings.Get("Media_Bit_Depth"), video.BitDepth > 0 ? ResourceStrings.Format("Media_Bits", video.BitDepth) : ""),
        (ResourceStrings.Get("Media_Chroma"), video.Chroma),
        (ResourceStrings.Get("Media_Range"), video.Range),
        (ResourceStrings.Get("Media_Peak"), video.Peak > 0 ? $"{video.Peak} nits" : ""),
        (ResourceStrings.Get("Media_Primaries"), video.Primaries),
        (ResourceStrings.Get("Media_Transfer"), video.Transfer),
        (ResourceStrings.Get("Media_Matrix"), video.Matrix),
        (ResourceStrings.Get("Media_Levels"), video.Levels switch
        {
            "limited" => ResourceStrings.Get("Media_Levels_Limited"),
            "full" => ResourceStrings.Get("Media_Levels_Full"),
            _ => "",
        }),
        (ResourceStrings.Get("Media_Rotation"), video.Rotation > 0 ? $"{video.Rotation}°" : ""));

    private static Border? AudioCard(AudioStream audio, string title) => PropertyForm.ValueCard(title,
        (ResourceStrings.Get("Common_Title"), audio.Title),
        (ResourceStrings.Get("Media_Language"), Language(audio.Language)),
        (ResourceStrings.Get("Media_Codec"), audio.Codec),
        (ResourceStrings.Get("Media_Profile"), audio.Profile),
        (ResourceStrings.Get("Media_Channels"), audio.Layout.Length > 0 ? audio.Layout : audio.Channels > 0 ? audio.Channels.ToString(CultureInfo.CurrentCulture) : ""),
        (ResourceStrings.Get("Media_Sample_Rate"), audio.SampleRate > 0 ? (audio.SampleRate / 1000.0).ToString("0.###", CultureInfo.CurrentCulture) + " kHz" : ""),
        (ResourceStrings.Get("Common_Bitrate"), Kbps(audio.Kbps)));

    private static (string, string) SubtitleRow(SubtitleStream subtitle, int index)
    {
        var language = Language(subtitle.Language);
        var name = language.Length > 0 ? language : subtitle.Title.Length > 0 ? subtitle.Title : ResourceStrings.Format("Media_Track", index + 1);
        return (name, Join(
            subtitle.Title == name ? "" : subtitle.Title,
            subtitle.Codec,
            subtitle.IsForced ? ResourceStrings.Get("Media_Forced") : "",
            subtitle.IsForDeaf ? "SDH" : ""));
    }

    private static (string, string) ChapterRow(MediaChapter chapter, int index) =>
        (chapter.StartMs > 0 ? Time(chapter.StartMs) : "0:00", chapter.Title.Length > 0 ? chapter.Title : ResourceStrings.Format("Media_Chapter", index + 1));

    private static Border ListCard(string title, IEnumerable<(string Label, string Text)> rows) => UiHelpers.Card(new StackPanel
    {
        Spacing = 8,
        Children = { PropertyForm.Heading(title), PropertyForm.Rows(rows.Select(row => PropertyForm.Value(row.Label, row.Text)).ToArray()) }
    });
}
