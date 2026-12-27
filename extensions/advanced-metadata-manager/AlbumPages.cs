using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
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
    // The rows are made in code, as the extension has no pages of its own in XAML.
    private const string ItemTemplate =
        "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ContentControl IsTabStop='False' HorizontalContentAlignment='Stretch'/></DataTemplate>";

    private readonly AlbumPropertiesViewModel vm;

    public AlbumSongsPage(AlbumPropertiesViewModel vm)
    {
        this.vm = vm;
        var number = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Content = ResourceStrings.Get("Album_Number_Songs") };
        number.Click += (_, _) => vm.NumberSongs();
        Grid.SetRow(number, 1);

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            // Tab goes from field to field instead of leaving the list.
            TabNavigation = KeyboardNavigationMode.Local,
            Padding = new Thickness(4),
            ItemContainerStyle = new Style(typeof(ListViewItem))
            {
                Setters =
                {
                    new Setter(PaddingProperty, new Thickness(0)),
                    new Setter(MinHeightProperty, 0d),
                    new Setter(IsTabStopProperty, false),
                    new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch)
                }
            },
            ItemTemplate = (DataTemplate)XamlReader.Load(ItemTemplate)
        };
        AutomationProperties.SetName(list, ResourceStrings.Get("Album_Tab_Songs"));
        list.ContainerContentChanging += OnContainerContentChanging;
        list.ItemsSource = Items(vm.Songs);

        var card = UiHelpers.Card(list);
        card.Padding = new Thickness(0);
        card.VerticalAlignment = VerticalAlignment.Top;
        var page = new Grid { RowSpacing = 8, Children = { card, number } };
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = page;
    }

    // The songs, with the name of the disc before each when there are several.
    private static List<object> Items(IReadOnlyList<AlbumSongRow> songs)
    {
        var discs = songs.GroupBy(row => row.Song.Disc).ToArray();
        var items = new List<object>();
        foreach (var disc in discs)
        {
            if (discs.Length > 1) items.Add(disc.Key > 0 ? $"{ResourceStrings.Get("Details_Disc")} {disc.Key}" : ResourceStrings.Get("Album_No_Disc"));
            items.AddRange(disc);
        }
        return items;
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not ContentControl content) return;
        args.Handled = true;
        if (args.InRecycleQueue)
        {
            content.Content = null;
            return;
        }
        if (args.Item is AlbumSongRow song)
        {
            content.Content = new AlbumSongRowView(song, vm.OpenSongCommand);
            AutomationProperties.SetName(args.ItemContainer, song.Title);
        }
        else if (args.Item is string disc)
        {
            var heading = PropertyForm.Heading(disc);
            heading.Margin = new Thickness(12, args.ItemIndex == 0 ? 8 : 16, 12, 4);
            content.Content = heading;
            AutomationProperties.SetName(args.ItemContainer, disc);
        }
    }
}

/// <summary>A song of the album. The button that opens its own properties shows while the pointer or the focus is on it.</summary>
internal sealed partial class AlbumSongRowView : UserControl
{
    private readonly Button edit;
    private readonly Grid grid;
    private bool isPointerOver;
    private bool hasFocus;

    public AlbumSongRowView(AlbumSongRow row, ICommand openSong)
    {
        IsTabStop = false;
        var track = Box(row, nameof(row.Track), ResourceStrings.Get("Details_Track_Number"));
        track.PlaceholderText = "–";
        track.TextAlignment = TextAlignment.Center;
        track.MinWidth = 0;
        track.Padding = new Thickness(4, 5, 4, 6);
        var title = Box(row, nameof(row.Title), ResourceStrings.Get("Common_Title"));
        // A song without a title is still told apart by its file.
        title.PlaceholderText = System.IO.Path.GetFileNameWithoutExtension(row.Song.Path);
        Grid.SetColumn(title, 1);
        edit = UiHelpers.IconButton("\uE70F", ResourceStrings.Get("Album_Song_Properties"));
        edit.Command = openSong;
        edit.CommandParameter = row;
        edit.Opacity = 0;
        Grid.SetColumn(edit, 2);
        var duration = PropertyForm.Label(row.Duration);
        Grid.SetColumn(duration, 3);

        grid = new Grid
        {
            ColumnSpacing = 4,
            Height = 38,
            Padding = new Thickness(4, 0, 12, 0),
            CornerRadius = new CornerRadius(4),
            // Without a colour the empty parts would not notice the pointer.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { track, title, edit, duration }
        };
        foreach (var width in new[] { new GridLength(40), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Content = grid;

        PointerEntered += (_, _) => { isPointerOver = true; Update(); };
        PointerExited += (_, _) => { isPointerOver = false; Update(); };
        PointerCanceled += (_, _) => { isPointerOver = false; Update(); };
        GotFocus += (_, _) => { hasFocus = true; Update(); };
        LostFocus += (_, _) => { hasFocus = false; Update(); };
    }

    private void Update()
    {
        edit.Opacity = isPointerOver || hasFocus ? 1 : 0;
        grid.Background = isPointerOver ? UiHelpers.Theme<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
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
