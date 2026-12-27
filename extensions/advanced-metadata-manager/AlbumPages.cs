using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Automation;

namespace Rise.Amm;

/// <summary>What all the songs of the album have.</summary>
public sealed class AlbumDetailsPage : Page
{
    public AlbumDetailsPage(AlbumPropertiesViewModel vm)
    {
        var form = new PropertyForm(vm);
        (string, FrameworkElement, double) Field(string label, string property) =>
            form.Field(ResourceStrings.Get(label), property, vm.PlaceholderFor(property));

        Content = PropertyForm.Cards(
            UiHelpers.Card(new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    form.Header(112, 112, "\uE93C", nameof(vm.Album), nameof(vm.HeaderSubtitle)),
                    UiHelpers.CardDivider(),
                    PropertyForm.Rows(
                        Field("Common_Album", nameof(vm.Album)),
                        Field("Details_Album_Artist", nameof(vm.AlbumArtist)),
                        Field("Details_Artists", nameof(vm.Artist)),
                        Field("Common_Genre", nameof(vm.Genres)),
                        Field("Details_Release_Year", nameof(vm.Year)),
                        form.Rating(vm.Rating, vm.ChangeRating, vm.PlaceholderFor("Rating")))
                }
            }),
            UiHelpers.Card(PropertyForm.Rows(
                Field("Details_Track_Count", nameof(vm.TrackCount)),
                Field("Details_Disc", nameof(vm.Disc)),
                Field("Details_Disc_Count", nameof(vm.DiscCount)))),
            UiHelpers.Card(PropertyForm.Rows(
                Field("Details_Composers", nameof(vm.Composers)),
                Field("Details_Conductor", nameof(vm.Conductor)),
                Field("Details_Grouping", nameof(vm.Grouping)),
                Field("Album_Label", nameof(vm.Publisher)),
                Field("Details_Encoded_By", nameof(vm.EncodedBy)),
                Field("Common_Copyright", nameof(vm.Copyright)))),
            UiHelpers.Card(form.LongField(ResourceStrings.Get("Common_Comments"), nameof(vm.Comment), vm.PlaceholderFor(nameof(vm.Comment)))));
    }
}

/// <summary>The songs, with their numbers and titles to edit.</summary>
public sealed partial class AlbumSongsPage : Page
{
    public AlbumSongsPage(AlbumPropertiesViewModel vm)
    {
        var number = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Content = ResourceStrings.Get("Album_Number_Songs") };
        number.Click += (_, _) => vm.NumberSongs();

        var discs = vm.Songs.GroupBy(row => row.Song.Disc).ToArray();
        var cards = new List<UIElement?>();
        foreach (var disc in discs)
        {
            // Only makes the rows in view, as an unknown album can have thousands of songs.
            var list = new ItemsRepeater { ItemsSource = disc.ToArray(), ItemTemplate = new RowFactory() };
            var card = new StackPanel { Spacing = 8 };
            if (discs.Length > 1)
                card.Children.Add(PropertyForm.Heading(disc.Key > 0 ? $"{ResourceStrings.Get("Details_Disc")} {disc.Key}" : ResourceStrings.Get("Album_No_Disc")));
            card.Children.Add(list);
            var frame = UiHelpers.Card(card);
            frame.Padding = new Thickness(8, 12, 16, 12);
            if (discs.Length > 1) ((FrameworkElement)card.Children[0]).Margin = new Thickness(8, 0, 0, 0);
            cards.Add(frame);
        }
        cards.Add(number);
        Content = PropertyForm.Cards(cards.ToArray());
    }

    private sealed partial class RowFactory : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var row = (AlbumSongRow)args.Data;
            var track = Box(row, nameof(row.Track), ResourceStrings.Get("Details_Track_Number"));
            track.PlaceholderText = "–";
            track.TextAlignment = TextAlignment.Center;
            track.MinWidth = 0;
            track.Padding = new Thickness(4, 5, 4, 6);
            var title = Box(row, nameof(row.Title), ResourceStrings.Get("Common_Title"));
            // A song without a title is still told apart by its file.
            title.PlaceholderText = System.IO.Path.GetFileNameWithoutExtension(row.Song.Path);
            Grid.SetColumn(title, 1);
            var duration = PropertyForm.Label(row.Duration);
            Grid.SetColumn(duration, 2);

            var grid = new Grid { ColumnSpacing = 4, Height = 38 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(track);
            grid.Children.Add(title);
            grid.Children.Add(duration);
            return grid;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
        }

        private static TextBox Box(AlbumSongRow row, string property, string name)
        {
            var box = PropertyForm.MakeBox();
            box.VerticalAlignment = VerticalAlignment.Center;
            box.IsReadOnly = !row.Song.IsKnown;
            box.SetBinding(TextBox.TextProperty, UiHelpers.Bind(row, property, BindingMode.TwoWay));
            AutomationProperties.SetName(box, name);
            return box;
        }
    }
}

/// <summary>What the files are like together.</summary>
public sealed class AlbumFilesPage : Page
{
    public AlbumFilesPage(AlbumPropertiesViewModel vm)
    {
        var files = vm.Files;
        var location = new HyperlinkButton
        {
            Style = UiHelpers.InlineLinkButtonStyle(),
            Margin = new Thickness(10, 0, 0, 0),
            Content = new TextBlock { Text = files.Location, TextWrapping = TextWrapping.Wrap },
            Command = vm.OpenFileLocationCommand
        };
        var open = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Command = vm.OpenFileLocationCommand,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { FontSize = 16, Glyph = "\uEC50" }, new TextBlock { Text = ResourceStrings.Get("Common_Open_File_Location") } }
            }
        };
        Content = PropertyForm.Cards(
            UiHelpers.Card(new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    PropertyForm.Rows(
                        PropertyForm.Value(ResourceStrings.Get("Album_Contains"), files.Count),
                        PropertyForm.Value(ResourceStrings.Get("Common_Duration"), files.Length),
                        PropertyForm.Value(ResourceStrings.Get("Common_File_Type"), files.Types),
                        PropertyForm.Value(ResourceStrings.Get("Common_Bitrate"), files.Bitrate)),
                    UiHelpers.CardDivider(),
                    PropertyForm.Rows(
                        (ResourceStrings.Get("Common_Location"), location, 0),
                        PropertyForm.Value(ResourceStrings.Get("Common_Size"), files.Size)),
                    UiHelpers.CardDivider(),
                    PropertyForm.Rows(
                        PropertyForm.Value(ResourceStrings.Get("File_Created"), files.Created),
                        PropertyForm.Value(ResourceStrings.Get("File_Modified"), files.Modified))
                }
            }),
            open);
    }
}
