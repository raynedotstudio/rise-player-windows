using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System;
using System.IO;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class SettingsWindow : Window
{
    private const int BaseWidth = 840;
    private const int BaseHeight = 720;

    private readonly SettingsView settingsView;

    public SettingsWindow(Func<IntPtr, PlayerViewModel> createViewModel, Action<ElementTheme> onThemeChanged)
    {
        InitializeComponent();
        // A window cannot take its title from the resources by itself.
        Title = Strings.Get("Settings_Title.Text");
        WindowBackdropService.Apply(this, WindowBackground);

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var viewModel = createViewModel(handle);
        SettingsTitleBar.Window = this;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App", "App.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        var scale = WindowDpi.ResizeScaled(AppWindow, handle, BaseWidth, BaseHeight);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = WindowDpi.Scaled(520, scale);
            presenter.PreferredMinimumHeight = WindowDpi.Scaled(480, scale);
        }

        RootGrid.RequestedTheme = PlayerSettingsStore.Instance.Theme;
        settingsView = new SettingsView(viewModel, theme =>
        {
            RootGrid.RequestedTheme = theme;
            onThemeChanged(theme);
        });
        SettingsHost.Content = settingsView;
    }

    internal System.Threading.Tasks.Task RunSettingsSelfTestAsync(Action<string> log) =>
        settingsView.RunSettingsSelfTestAsync(log);

    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args) =>
        Rise.App.Player.Extensions.FeedbackShortcut.TryHandle(args);
}
