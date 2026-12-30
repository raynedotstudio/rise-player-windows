using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>How the playing song and the controls look.</summary>
public sealed partial class SettingsNowPlayingGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsNowPlayingGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ResponsiveWidth.SetMinimum(DismissControlsCombo, 180, e.NewSize.Width);
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            ShowControlsWhenPausedToggle.IsOn = Preferences.ControlsShowWhenPaused;
            ComboBoxTagHelper.SelectByTag(DismissControlsCombo, Preferences.ControlsDismissSeconds.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnShowControlsWhenPausedToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ControlsShowWhenPaused = ShowControlsWhenPausedToggle.IsOn;
        ViewModel.NotifyControlsVisibilityChanged();
    }

    private void OnDismissControlsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || DismissControlsCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out var seconds))
        {
            Preferences.ControlsDismissSeconds = seconds;
            ViewModel.NotifyControlsVisibilityChanged();
        }
    }
}
