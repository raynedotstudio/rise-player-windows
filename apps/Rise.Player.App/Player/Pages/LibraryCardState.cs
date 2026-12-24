using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player;

public enum LibraryCardSize
{
    Small,
    Medium,
    Large
}

// Per-card display state for the album grid. Bound from the card template and updated by the View menu.
public sealed class LibraryCardState : INotifyPropertyChanged
{
    private LibraryCardSize size = LibraryCardSize.Medium;
    private ImageSource? cover;
    private ImageSource? logo;
    private Visibility artVisibility = Visibility.Visible;
    private Visibility placeholderVisibility = Visibility.Visible;
    private Visibility artContainerVisibility = Visibility.Visible;
    private Visibility titleVisibility = Visibility.Visible;
    private Visibility artistVisibility = Visibility.Visible;
    private Visibility logoVisibility = Visibility.Collapsed;
    private Visibility trackCountVisibility = Visibility.Collapsed;
    private Visibility runtimeVisibility = Visibility.Collapsed;
    private Visibility yearVisibility = Visibility.Collapsed;
    private Visibility ratingVisibility = Visibility.Collapsed;
    private Visibility detailsVisibility = Visibility.Collapsed;
    private Visibility playButtonVisibility = Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;

    // For x:Load, so a card does not build the lines the View menu has turned off. A rating alone is dozens of controls.
    public static bool IsShown(Visibility visibility) => visibility == Visibility.Visible;

    // Set once a card's art has been fetched, so a template swap does not fetch it again.
    public bool ArtLoaded { get; set; }

    public double CardWidth => size switch { LibraryCardSize.Small => 128, LibraryCardSize.Medium => 168, _ => 224 };

    public double ArtHeight => size switch { LibraryCardSize.Small => 120, LibraryCardSize.Medium => 160, _ => 216 };

    public double VerticalArtSize => CardWidth - 8;

    public double HorizontalCardWidth => size switch { LibraryCardSize.Small => 224, LibraryCardSize.Medium => 278, _ => 344 };

    public double HorizontalArtSize => size switch { LibraryCardSize.Small => 56, LibraryCardSize.Medium => 80, _ => 104 };

    public double PlaceholderFontSize => size switch { LibraryCardSize.Small => 40, LibraryCardSize.Medium => 56, _ => 72 };

    // Video cards use a 16:9 thumbnail in both directions; medium matches the original 232x128 tile.
    public double VideoCardWidth => size switch { LibraryCardSize.Small => 184, LibraryCardSize.Medium => 232, _ => 300 };

    public double VideoArtHeight => size switch { LibraryCardSize.Small => 104, LibraryCardSize.Medium => 128, _ => 168 };

    public double VideoPlaceholderFontSize => size switch { LibraryCardSize.Small => 36, LibraryCardSize.Medium => 44, _ => 56 };

    public double VideoHorizontalCardWidth => size switch { LibraryCardSize.Small => 260, LibraryCardSize.Medium => 320, _ => 396 };

    public double VideoHorizontalArtWidth => size switch { LibraryCardSize.Small => 112, LibraryCardSize.Medium => 144, _ => 176 };

    public double VideoHorizontalArtHeight => size switch { LibraryCardSize.Small => 63, LibraryCardSize.Medium => 81, _ => 99 };

    public double VideoHorizontalPlaceholderFontSize => size switch { LibraryCardSize.Small => 26, LibraryCardSize.Medium => 32, _ => 40 };

    public void SetSize(LibraryCardSize value)
    {
        if (size == value) return;
        size = value;
        foreach (var name in new[]
        {
            nameof(CardWidth), nameof(ArtHeight), nameof(VerticalArtSize),
            nameof(HorizontalCardWidth), nameof(HorizontalArtSize), nameof(PlaceholderFontSize),
            nameof(VideoCardWidth), nameof(VideoArtHeight), nameof(VideoPlaceholderFontSize),
            nameof(VideoHorizontalCardWidth), nameof(VideoHorizontalArtWidth),
            nameof(VideoHorizontalArtHeight), nameof(VideoHorizontalPlaceholderFontSize)
        })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public ImageSource? Cover
    {
        get => cover;
        set => Set(ref cover, value);
    }

    public ImageSource? Logo
    {
        get => logo;
        set => Set(ref logo, value);
    }

    public Visibility ArtVisibility
    {
        get => artVisibility;
        set => Set(ref artVisibility, value);
    }

    public Visibility PlaceholderVisibility
    {
        get => placeholderVisibility;
        set => Set(ref placeholderVisibility, value);
    }

    // Hides the whole art container, not just its contents.
    public Visibility ArtContainerVisibility
    {
        get => artContainerVisibility;
        set
        {
            if (artContainerVisibility == value) return;
            Set(ref artContainerVisibility, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InlineSourceVisibility)));
        }
    }

    // A card whose art container is hidden has no artwork to carry its streaming service's logo, so the logo
    // shows with the text instead.
    public Visibility InlineSourceVisibility => artContainerVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    public Visibility TitleVisibility
    {
        get => titleVisibility;
        set => Set(ref titleVisibility, value);
    }

    public Visibility ArtistVisibility
    {
        get => artistVisibility;
        set => Set(ref artistVisibility, value);
    }

    public Visibility LogoVisibility
    {
        get => logoVisibility;
        set => Set(ref logoVisibility, value);
    }

    public Visibility TrackCountVisibility
    {
        get => trackCountVisibility;
        set => Set(ref trackCountVisibility, value);
    }

    public Visibility RuntimeVisibility
    {
        get => runtimeVisibility;
        set => Set(ref runtimeVisibility, value);
    }

    public Visibility YearVisibility
    {
        get => yearVisibility;
        set => Set(ref yearVisibility, value);
    }

    public Visibility RatingVisibility
    {
        get => ratingVisibility;
        set => Set(ref ratingVisibility, value);
    }

    public Visibility DetailsVisibility
    {
        get => detailsVisibility;
        set => Set(ref detailsVisibility, value);
    }

    public Visibility PlayButtonVisibility
    {
        get => playButtonVisibility;
        set => Set(ref playButtonVisibility, value);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
