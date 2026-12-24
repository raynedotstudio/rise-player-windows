using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class AdvancedConsoleWindow : Window
{
    private const int BaseWidth = 480;
    private const int BaseHeight = 640;

    public AdvancedConsoleWindow(PlayerViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropService.Apply(this, WindowBackground);
        ViewModel = viewModel;

        Title = Strings.Get("Advanced_Title.Text");
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConsoleTitleBar.Window = this;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App", "App.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        var scale = WindowDpi.ResizeScaled(AppWindow, handle, BaseWidth, BaseHeight);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = WindowDpi.Scaled(360, scale);
            presenter.PreferredMinimumHeight = WindowDpi.Scaled(420, scale);
        }

        RootGrid.RequestedTheme = PlayerSettingsStore.Instance.LoadTheme();
        ViewModel.PropertyChanged += OnViewModelChanged;
        RefreshNotices();
    }

    public PlayerViewModel ViewModel { get; }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args) =>
        Rise.App.Player.Extensions.FeedbackShortcut.TryHandle(args);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PlayerViewModel.Error)) RefreshNotices();
    }

    // Shows the current error as a notice. Errors stay until the window is closed.
    private void RefreshNotices()
    {
        var error = ViewModel.Error;
        var brushCritical = Rise.App.Player.LibraryHubController.ThemeBrush(RootGrid.ActualTheme, "SystemFillColorCriticalBrush");
        NoticeList.ItemsSource = string.IsNullOrWhiteSpace(error)
            ? null
            : new List<NoticeItem> { new NoticeItem(Strings.Get("Ui_Error_Title.Text"), error, "\uE783", brushCritical, isError: true) };
        NoticeList.Visibility = string.IsNullOrWhiteSpace(error) ? Visibility.Collapsed : Visibility.Visible;
    }
}
