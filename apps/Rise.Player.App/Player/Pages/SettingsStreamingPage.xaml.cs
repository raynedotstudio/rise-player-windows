using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>The music services: their accounts, and which is used for what.</summary>
public sealed partial class SettingsStreamingPage : UserControl
{
    public SettingsStreamingPage()
    {
        StreamingServices = new StreamingServicesSettingsViewModel(new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
        InitializeComponent();
        Loaded += (_, _) => StreamingServices.Subscribe();
        Unloaded += (_, _) => StreamingServices.Unsubscribe();
    }

    public StreamingServicesSettingsViewModel StreamingServices { get; }

    internal void SyncFromState() => StreamingServices.Refresh();
}
