using Microsoft.UI.Xaml.Controls;

namespace Rise.Amm;

/// <summary>What a video's tags say about it.</summary>
public sealed class VideoDetailsPage : Page
{
    public VideoDetailsPage(SongPropertiesViewModel vm)
    {
        var form = new PropertyForm(vm);
        Content = PropertyForm.Cards(
            UiHelpers.Card(new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    form.Header(128, 72, "\uE8B2", nameof(vm.Title), nameof(vm.HeaderSubtitle), nameof(vm.Still)),
                    UiHelpers.CardDivider(),
                    PropertyForm.Rows(
                        form.Field(ResourceStrings.Get("Common_Title"), nameof(vm.Title)),
                        form.Field(ResourceStrings.Get("Common_Subtitle"), nameof(vm.Subtitle)),
                        form.Field(ResourceStrings.Get("Common_Genre"), nameof(vm.Genres), vm.ValuesOf(nameof(vm.Genres))),
                        form.Field(ResourceStrings.Get("Details_Release_Year"), nameof(vm.Year)),
                        form.Field(ResourceStrings.Get("Details_Age_Rating"), nameof(vm.AgeRating)),
                        form.Rating(vm.Rating, value => vm.Rating = value))
                }
            }),
            UiHelpers.Card(form.LongField(ResourceStrings.Get("Details_Description"), nameof(vm.Description))),
            UiHelpers.Card(PropertyForm.Rows(
                form.Field(ResourceStrings.Get("Details_Cast"), nameof(vm.Artist), vm.ValuesOf(nameof(vm.Artist))),
                form.Field(ResourceStrings.Get("Details_Directors"), nameof(vm.Directors), vm.ValuesOf(nameof(vm.Directors))),
                form.Field(ResourceStrings.Get("Details_Producers"), nameof(vm.Producers), vm.ValuesOf(nameof(vm.Producers))),
                form.Field(ResourceStrings.Get("Details_Writers"), nameof(vm.Writers), vm.ValuesOf(nameof(vm.Writers))),
                form.Field(ResourceStrings.Get("Details_Composers"), nameof(vm.Composers), vm.ValuesOf(nameof(vm.Composers))))),
            UiHelpers.Card(PropertyForm.Rows(
                form.Field(ResourceStrings.Get("Details_Show"), nameof(vm.Show)),
                form.Field(ResourceStrings.Get("Details_Season"), nameof(vm.Season)),
                form.Field(ResourceStrings.Get("Details_Episode"), nameof(vm.Episode)),
                form.Field(ResourceStrings.Get("Details_Network"), nameof(vm.Network)))),
            UiHelpers.Card(PropertyForm.Rows(
                form.Field(ResourceStrings.Get("Details_Studio"), nameof(vm.Publisher)),
                form.Field(ResourceStrings.Get("Details_Tags"), nameof(vm.Keywords), vm.ValuesOf(nameof(vm.Keywords))),
                form.Field(ResourceStrings.Get("Details_Encoded_By"), nameof(vm.EncodedBy)),
                form.Field(ResourceStrings.Get("Common_Copyright"), nameof(vm.Copyright)))),
            UiHelpers.Card(form.LongField(ResourceStrings.Get("Common_Comments"), nameof(vm.Comment))));
    }
}
