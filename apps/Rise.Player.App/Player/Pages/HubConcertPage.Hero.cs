using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Windows.UI;

namespace Rise.App.Player;

// The artist's photo or video, logo and colour, shown as the artist's own page shows them.
public sealed partial class HubConcertPage
{
    // The hero moves at a fraction of the scroll speed to give a parallax effect.
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;

    private PageMotionArt motion = null!;
    private Color? sourceColour;

    /// <summary>The artist's colour, for the hub to tint the window with.</summary>
    public event EventHandler<Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;

    /// <summary>Whether the page takes its colour from the artist's photo.</summary>
    internal bool IsTinted => Look.Current.ArtistTint;

    private void SetUpHero()
    {
        motion = new PageMotionArt(Hero);
        HeroMedia.Visibility = Look.Current.HeaderArt.ToVisibility();
        Hero.SizeChanged += (_, _) => SizeHero();
        Loaded += OnFirstLoaded;
    }

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, _ => ApplyPageColours(), ApplyPageLook);
        ApplyPageColours();
    }

    private void SizeHero()
    {
        HeroMedia.Height = Math.Max(HeroHeight, Hero.ActualHeight) * 2.5;
        HeroMedia.Width = Root.ActualWidth;
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => SizeHero();

    private void OnPageScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        HeroImageOffset.Y = -PageScroll.VerticalOffset * (1 - ParallaxFactor);
        motion.SetInView(PageScroll.VerticalOffset < Hero.ActualHeight);
    }

    private string ArtistName => concert?.Artist ?? item.Title;

    // The photo is often on disk already, so it shows as soon as it is read and Apple's colour and video follow.
    private async Task LoadHeroAsync()
    {
        var found = ArtistCardArtwork.LoadHeroMediaAsync(ArtistName, concert?.ArtistId, settings, CancellationToken.None);
        var photo = await ArtistCardArtwork.LoadAsync(ArtistName, ApplePicture.Photo, settings, RequestPriority.Page, concert?.ArtistId);
        // The concert's page has a picture too.
        if (photo is null && Uri.TryCreate(concert?.ArtworkUrl ?? item.ArtworkUrl, UriKind.Absolute, out var picture)) photo = picture;
        if (photo is not null && IsLoaded)
        {
            HeroImage.Source = LibraryHubController.ToLargeBitmap(photo);
            HeroImage.Visibility = Visibility.Visible;
            FadeInHero();
        }

        var media = await found;
        var colour = media?.BackgroundColor;
        if (colour is null && photo is { IsFile: true }) colour = await ArtistArtColor.DominantAsync(photo);
        if (!IsLoaded) return;
        if (colour is { } background)
        {
            sourceColour = background;
            ApplyPageColours();
        }
        // The video fades into the page's colour, so a page without one keeps the photo.
        if (media?.Video is { } video && IsTinted && Look.Current.HeaderArt) StartVideo(video);
    }

    // The photo stays until the first frame is ready.
    private void StartVideo(Uri video) => motion.Play(video, HeroVideo, isShown =>
    {
        HeroVideo.Visibility = isShown.ToVisibility();
        HeroVideoFade.Visibility = isShown.ToVisibility();
        HeroImage.Visibility = (!isShown).ToVisibility();
        if (isShown) FadeInHero();
    });

    // The logo stands in for the name, so the name is only hidden once a logo has loaded.
    private async Task LoadLogoAsync()
    {
        var logo = await ArtistCardArtwork.LoadAsync(ArtistName, ApplePicture.Logo, settings, RequestPriority.Page, concert?.ArtistId);
        if (logo is null) return;
        var tinted = await ArtistLogoTint.ForThemeAsync(logo, ActualTheme == ElementTheme.Light);
        ArtistLogo.Source = LibraryHubController.ToBitmap(tinted);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ArtistLogo, ArtistName);
        ArtistLogo.Visibility = Visibility.Visible;
        ArtistNameView.Visibility = Visibility.Collapsed;
    }

    private void OnPageThemeChanged(FrameworkElement sender, object args)
    {
        ApplyPageColours();
        if (concert is not null) host.Run(LoadLogoAsync);
    }

    private void ApplyPageLook()
    {
        HeroMedia.Visibility = Look.Current.HeaderArt.ToVisibility();
        ApplyPageColours();
    }

    internal void RestoreWindowThemeAndTint() => ApplyPageColours();

    // A light tint with dark text in the light theme, and a deep shade with light text in the dark one.
    private void ApplyPageColours()
    {
        if (sourceColour is not { } source)
        {
            TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
            return;
        }
        if (!IsTinted)
        {
            FadeInBackground(Microsoft.UI.Colors.Transparent);
            TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
            TintRequested?.Invoke(this, source);
            return;
        }
        var (background, text) = ArtistArtColor.ForTheme(source, ActualTheme == ElementTheme.Light);
        var pageColour = settings.AdaptiveAppTheme ? source : background;
        FadeInBackground(pageColour);
        TextBrush.Color = text;
        TintRequested?.Invoke(this, pageColour);
        AppThemeRequested?.Invoke(this, ArtistArtColor.IsLight(source) ? ElementTheme.Light : ElementTheme.Dark);
    }

    private void FadeInBackground(Color colour)
    {
        Animate(new ColorAnimation { From = PageTint.Color, To = colour, EnableDependentAnimation = true }, PageTint, "Color");
        // The video's fade uses the page's colour more and more, so it runs into the background.
        byte[] alphas = [0, 0x60, 0xC0, 0xFF];
        var stops = HeroVideoFadeBrush.GradientStops;
        for (var i = 0; i < stops.Count && i < alphas.Length; i++)
            stops[i].Color = Color.FromArgb(Math.Min(alphas[i], colour.A), colour.R, colour.G, colour.B);
    }

    private void FadeInHero() => Animate(new DoubleAnimation { To = 1 }, HeroMedia, "Opacity");

    private static void Animate(Timeline animation, DependencyObject target, string property)
    {
        animation.Duration = new Duration(TimeSpan.FromMilliseconds(400));
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Play();
    }
}
