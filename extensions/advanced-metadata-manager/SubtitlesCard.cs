using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.IO;
using System.Linq;

namespace Rise.Amm;

/// <summary>The subtitles inside a video, with buttons to take them out and put in others.</summary>
internal sealed partial class SubtitlesCard : UserControl
{
    private readonly SubtitlesViewModel vm;

    public SubtitlesCard(SubtitlesViewModel vm)
    {
        this.vm = vm;
        Loaded += (_, _) => vm.Changed += OnChanged;
        Unloaded += (_, _) => vm.Changed -= OnChanged;
        Show();
    }

    private void OnChanged(object? sender, System.EventArgs e) => Show();

    private void Show()
    {
        var panel = new StackPanel { Spacing = 12, Children = { PropertyForm.Heading(ResourceStrings.Get("Details_Subtitles")) } };
        for (var i = 0; i < vm.Tracks.Count; i++) panel.Children.Add(TrackRow(vm.Tracks[i], i));
        foreach (var file in vm.Added) panel.Children.Add(AddedRow(file));
        if (vm.Problem.Length > 0)
            panel.Children.Add(new TextBlock { Text = vm.Problem, TextWrapping = TextWrapping.Wrap, Foreground = UiHelpers.Theme<Brush>("SystemFillColorCriticalBrush") });
        if (vm.CanEdit)
        {
            panel.Children.Add(new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Command = vm.AddCommand,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { new FontIcon { FontSize = 16, Glyph = "\uE710" }, new TextBlock { Text = ResourceStrings.Get("Subtitles_Add") } }
                }
            });
        }
        else if (vm.Tracks.Count == 0)
        {
            panel.Children.Add(PropertyForm.Label(ResourceStrings.Get("Subtitles_Not_Possible")));
        }
        Content = UiHelpers.Card(panel);
    }

    private Grid TrackRow(SubtitleTrack track, int index)
    {
        var (name, about) = Describe(track.Language, track.Title, track.Format, track.IsForced, track.IsForDeaf, index);
        var isRemoved = vm.IsRemoved(track);
        Button? button = null;
        if (vm.CanEdit)
        {
            button = UiHelpers.IconButton(isRemoved ? "\uE7A7" : "\uE74D", ResourceStrings.Get(isRemoved ? "Subtitles_Keep" : "Subtitles_Remove"));
            button.Click += (_, _) => vm.Toggle(track);
        }
        return Row(name, about, isRemoved, button);
    }

    private StackPanel AddedRow(AddedSubtitles file)
    {
        var button = UiHelpers.IconButton("\uE74D", ResourceStrings.Get("Subtitles_Remove"));
        button.Click += (_, _) => vm.Remove(file);

        var language = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = vm.Languages,
            SelectedItem = vm.Languages.FirstOrDefault(known => known.Code == file.Language) ?? vm.Languages[0]
        };
        AutomationProperties.SetName(language, ResourceStrings.Get("Media_Language"));
        language.SelectionChanged += (_, _) => file.Language = (language.SelectedItem as SubtitleLanguage)?.Code ?? "";
        var forced = new CheckBox { MinWidth = 0, Content = ResourceStrings.Get("Media_Forced"), IsChecked = file.IsForced };
        forced.Click += (_, _) => file.IsForced = forced.IsChecked == true;
        Grid.SetColumn(forced, 1);

        var choices = new Grid { ColumnSpacing = 12, Children = { language, forced } };
        choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        choices.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var about = file.Count == 1 ? ResourceStrings.Get("Subtitles_One_Line") : ResourceStrings.Format("Subtitles_Lines", file.Count);
        return new StackPanel { Spacing = 6, Children = { Row(Path.GetFileName(file.Path), about, false, button), choices } };
    }

    internal static (string Name, string About) Describe(string code, string title, string format, bool isForced, bool isForDeaf, int index)
    {
        var language = MediaText.Language(code);
        var name = language.Length > 0 ? language : title.Length > 0 ? title : ResourceStrings.Format("Media_Track", index + 1);
        return (name, MediaText.Join(
            title == name ? "" : title,
            format,
            isForced ? ResourceStrings.Get("Media_Forced") : "",
            isForDeaf ? "SDH" : ""));
    }

    private static Grid Row(string name, string about, bool isRemoved, Button? button)
    {
        var title = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title } };
        if (isRemoved)
        {
            title.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            text.Opacity = 0.6;
        }
        if (about.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = about,
                Style = UiHelpers.Theme<Style>("CaptionTextBlockStyle"),
                Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        var grid = new Grid { ColumnSpacing = 8, Children = { text } };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (button is null) return grid;
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }
}
