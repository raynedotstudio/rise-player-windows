using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Rise.Amm;

public sealed class SongDetailsPage : Page
{
    public SongDetailsPage(SongPropertiesViewModel vm)
    {
        var form = new PropertyForm(vm);
        Content = PropertyForm.Cards(
            UiHelpers.Card(new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    form.Header(96, 96, "\uE8D6", nameof(vm.Title), nameof(vm.HeaderSubtitle)),
                    UiHelpers.CardDivider(),
                    PropertyForm.Rows(
                        form.Field(ResourceStrings.Get("Common_Title"), nameof(vm.Title)),
                        form.Field(ResourceStrings.Get("Details_Artists"), nameof(vm.Artist), vm.ValuesOf(nameof(vm.Artist))),
                        form.Field(ResourceStrings.Get("Common_Album"), nameof(vm.Album)),
                        form.Field(ResourceStrings.Get("Details_Track_Number"), nameof(vm.Track)),
                        form.Field(ResourceStrings.Get("Common_Genre"), nameof(vm.Genres), vm.ValuesOf(nameof(vm.Genres))),
                        form.Field(ResourceStrings.Get("Details_Release_Year"), nameof(vm.Year)))
                }
            }),
            UiHelpers.Card(PropertyForm.Rows(
                form.Field(ResourceStrings.Get("Details_Album_Artist"), nameof(vm.AlbumArtist), vm.ValuesOf(nameof(vm.AlbumArtist))),
                form.Field(ResourceStrings.Get("Details_Disc"), nameof(vm.Disc)),
                PropertyForm.Value(ResourceStrings.Get("Common_Bitrate"), vm.Bitrate.ToString(CultureInfo.CurrentCulture) + " kbps"),
                form.Rating(vm.Rating, value => vm.Rating = value))),
            UiHelpers.Card(PropertyForm.Rows(
                form.Field(ResourceStrings.Get("Common_Subtitle"), nameof(vm.Subtitle)),
                form.Field(ResourceStrings.Get("Details_Composers"), nameof(vm.Composers), vm.ValuesOf(nameof(vm.Composers))),
                form.Field(ResourceStrings.Get("Details_Conductor"), nameof(vm.Conductor)),
                form.Field(ResourceStrings.Get("Details_Grouping"), nameof(vm.Grouping)),
                form.Field("BPM", nameof(vm.BeatsPerMinute)),
                form.Field(ResourceStrings.Get("Details_Track_Count"), nameof(vm.TrackCount)),
                form.Field(ResourceStrings.Get("Details_Disc_Count"), nameof(vm.DiscCount)),
                form.Field(ResourceStrings.Get("Common_Copyright"), nameof(vm.Copyright)))),
            UiHelpers.Card(form.LongField(ResourceStrings.Get("Common_Comments"), nameof(vm.Comment))));
    }
}
