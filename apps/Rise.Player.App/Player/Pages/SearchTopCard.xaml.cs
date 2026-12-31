using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The search result that was most likely meant, larger than the others.</summary>
public sealed partial class SearchTopCard : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised as the result is opened or played.</summary>
    internal event Action? Opened;

    public SearchTopCard() => InitializeComponent();

    public LibraryHubEntry? Entry { get; private set; }

    public string Glyph { get; private set; } = "";

    internal void Show(LibraryHubEntry entry, SearchCategory category, StreamingProvider? provider)
    {
        Entry = entry;
        Glyph = category switch { SearchCategory.Artists => "\uE77B", SearchCategory.Videos => "\uE8B2", _ => "\uE8D6" };
        var kind = Strings.Get(category switch
        {
            SearchCategory.Artists => "Search_Kind_Artist",
            SearchCategory.Albums => "Search_Kind_Album",
            SearchCategory.Playlists => "Search_Kind_Playlist",
            SearchCategory.Videos => "Search_Kind_Video",
            _ => "Search_Kind_Song",
        });
        var details = category != SearchCategory.Artists && entry.Artist.Length > 0 ? $"{kind} \u00B7 {entry.Artist}" : kind;
        Details.Text = provider is { } service ? $"{details} \u00B7 {StreamingProviderNames.Of(service)}" : details;
        AutomationProperties.SetName(OpenButton, $"{entry.Title}, {Details.Text}");
        Art.CornerRadius = category == SearchCategory.Artists ? new CornerRadius(52) : new CornerRadius(8);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Entry)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Glyph)));
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        Opened?.Invoke();
        Entry?.OpenCommand?.Execute(null);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        Opened?.Invoke();
        Entry?.PlayCommand?.Execute(null);
    }
}
