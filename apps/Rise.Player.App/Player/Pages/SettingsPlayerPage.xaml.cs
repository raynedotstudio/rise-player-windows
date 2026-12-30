using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The player: what it shows, how it is controlled, and what plays next.</summary>
public sealed partial class SettingsPlayerPage : UserControl
{
    public SettingsPlayerPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowHeldBack();
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal SettingsViewModel Settings { get; set; } = null!;

    // There only while Smart queue was told to hold some songs back.
    private void ShowHeldBack()
    {
        var (less, never) = SuggestionStore.Count;
        HeldBackCard.Visibility = (less + never > 0).ToVisibility();
        HeldBackCard.Description = Strings.Format("Settings_HeldBack_Count", less, never);
    }

    private void OnClearHeldBackClick(object sender, RoutedEventArgs e) => ViewModel.Run(() =>
    {
        SuggestionStore.Clear();
        ShowHeldBack();
        return System.Threading.Tasks.Task.CompletedTask;
    });
}
