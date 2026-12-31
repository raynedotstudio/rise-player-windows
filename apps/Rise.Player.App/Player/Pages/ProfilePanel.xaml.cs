using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>Who is signed in to each streaming service, with a way in and out. Shown over the bottom of the sidebar.</summary>
public sealed partial class ProfilePanel : UserControl
{
    private readonly Action close;

    internal ProfilePanel(ProfileViewModel viewModel, Action close)
    {
        ViewModel = viewModel;
        this.close = close;
        InitializeComponent();
    }

    public ProfileViewModel ViewModel { get; }

    public static Visibility WhenSignedOut(bool isSignedIn) => (!isSignedIn).ToVisibility();

    // Signing in has a window of its own, which this would be in front of.
    private void OnActionClick(object sender, RoutedEventArgs e) => close();
}
