using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Rise.DeviceSupport;

internal sealed class DevicesPage : UserControl
{
    private readonly DevicesViewModel viewModel;
    private readonly Action<bool>? onEmptyChanged;
    private readonly ProgressRing scanningRing;
    private readonly TextBlock countText;
    private readonly StackPanel commandBar;
    private readonly Grid emptyView;
    private readonly GridView devicesGrid;

    public DevicesPage(DevicesViewModel viewModel, Action<bool>? onEmptyChanged = null)
    {
        this.viewModel = viewModel;
        this.onEmptyChanged = onEmptyChanged;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var root = new Grid
        {
            Margin = new Thickness(0, 48, 0, 0),
            RowSpacing = 8,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var refreshBtn = new Button
        {
            Command = viewModel.RefreshCommand,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE72C", FontSize = 16 },
                    new TextBlock { Text = ResourceStrings.Get("Devices_Refresh") },
                },
            },
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) && accentStyle is Style accent)
            refreshBtn.Style = accent;

        scanningRing = new ProgressRing
        {
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };

        countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
        };

        commandBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { scanningRing, countText },
        };
        Grid.SetRow(commandBar, 0);
        root.Children.Add(commandBar);

        emptyView = BuildEmptyState("\uE88E", ResourceStrings.Get("Devices_Empty_Title"), ResourceStrings.Get("Devices_Empty_Message"), refreshBtn);
        Grid.SetRow(emptyView, 1);
        root.Children.Add(emptyView);

        devicesGrid = new GridView
        {
            Margin = new Thickness(-52, 0, -52, 0),
            Padding = new Thickness(52, 0, 52, 0),
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.None,
            ItemsSource = viewModel.Devices,
            ItemTemplate = CreateHorizontalCardTemplate(),
        };
        if (Application.Current.Resources.TryGetValue("GridViewItemMediaCardStyle", out var cardStyle) && cardStyle is Style style)
            devicesGrid.ItemContainerStyle = style;

        devicesGrid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is MediaDeviceItemViewModel device)
                viewModel.OpenDeviceCommand.Execute(device);
        };
        devicesGrid.RightTapped += OnDeviceRightTapped;
        devicesGrid.ContainerContentChanging += OnContainerContentChanging;

        Grid.SetRow(devicesGrid, 1);
        root.Children.Add(devicesGrid);

        Content = root;
        viewModel.StateChanged += (_, _) => SyncState();
        Loaded += (_, _) =>
        {
            viewModel.SyncNow();
            SyncState();
        };
    }

    private void SyncState()
    {
        var empty = viewModel.IsEmpty;
        var showEmpty = empty && !viewModel.IsScanning;
        scanningRing.IsActive = viewModel.IsScanning;
        countText.Text = viewModel.DeviceCountText;
        countText.Visibility = viewModel.HasDevices ? Visibility.Visible : Visibility.Collapsed;
        commandBar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        devicesGrid.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        emptyView.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        onEmptyChanged?.Invoke(empty);
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not FrameworkElement container) return;
        container.PointerEntered -= OnCardPointerEntered;
        container.PointerExited -= OnCardPointerExited;
        container.PointerCanceled -= OnCardPointerExited;
        container.PointerEntered += OnCardPointerEntered;
        container.PointerExited += OnCardPointerExited;
        container.PointerCanceled += OnCardPointerExited;

        if (FindDescendantByName(container, "EjectButton") is Button btn)
        {
            btn.Click -= OnEjectButtonClick;
            btn.Click += OnEjectButtonClick;
        }
    }

    private void OnEjectButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MediaDeviceItemViewModel device })
            viewModel.EjectDeviceCommand.Execute(device);
    }

    private static void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject obj && FindDescendantByName(obj, "EjectButton") is UIElement btn)
            btn.Opacity = 1;
    }

    private static void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject obj && FindDescendantByName(obj, "EjectButton") is UIElement btn)
            btn.Opacity = 0;
    }

    private void OnDeviceRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (FindDevice(e.OriginalSource) is not { } device) return;

        var flyout = new MenuFlyout();
        var openItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Devices_OpenInExplorer"),
            Icon = new FontIcon { Glyph = "\uEC50" },
        };
        openItem.Click += (_, _) => _ = DevicesViewModel.OpenDeviceInExplorerAsync(device);

        var ejectItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Devices_Eject"),
            Icon = new FontIcon { Glyph = "\uF847" },
        };
        ejectItem.Click += (_, _) => viewModel.EjectDeviceCommand.Execute(device);

        var refreshItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("Devices_Refresh"),
            Icon = new FontIcon { Glyph = "\uE72C" },
        };
        refreshItem.Click += (_, _) => viewModel.RefreshCommand.Execute(null);

        flyout.Items.Add(openItem);
        flyout.Items.Add(ejectItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(refreshItem);
        flyout.ShowAt(devicesGrid, e.GetPosition(devicesGrid));
    }

    private static MediaDeviceItemViewModel? FindDevice(object source)
    {
        var current = source as DependencyObject;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: MediaDeviceItemViewModel device })
                return device;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static FrameworkElement? FindDescendantByName(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            var nested = FindDescendantByName(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static Grid BuildEmptyState(string glyph, string title, string message, UIElement? action = null)
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 64, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) },
                new TextBlock { Text = title, Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center },
                new TextBlock { Text = message, Style = Application.Current.Resources["BodyTextBlockStyle"] as Style, Opacity = 0.7, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        if (action is not null) stack.Children.Add(action);
        return new Grid
        {
            Margin = new Thickness(0, -108, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { stack },
        };
    }

    private static DataTemplate CreateHorizontalCardTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Grid Width="312" Padding="8" ColumnSpacing="14" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="*" />
                </Grid.ColumnDefinitions>
                <Grid Width="72" Height="72" CornerRadius="8" BorderThickness="1"
                      BorderBrush="{ThemeResource ControlStrokeColorSecondaryBrush}"
                      Background="{ThemeResource SolidBackgroundFillColorSecondaryBrush}">
                    <Image Source="{Binding IconBitmap}" Stretch="Uniform" Margin="6" />
                    <FontIcon Glyph="{Binding Glyph}" FontSize="28" Opacity="0.85"
                              Visibility="{Binding GlyphVisibility}" />
                    <Button x:Name="EjectButton" Width="30" Height="30" Margin="4" Padding="0"
                            HorizontalAlignment="Right" VerticalAlignment="Bottom" CornerRadius="99" Opacity="0"
                            Style="{ThemeResource AccentButtonStyle}">
                        <FontIcon FontFamily="Segoe Fluent Icons" Glyph="&#xF847;" FontSize="13" />
                    </Button>
                </Grid>
                <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2">
                    <TextBlock Text="{Binding Name}" Style="{ThemeResource BodyStrongTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <TextBlock Text="{Binding Subtitle}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <TextBlock Text="{Binding StorageText}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorTertiaryBrush}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <ProgressBar Height="3" Margin="0,4,0,0" Minimum="0" Maximum="100" Value="{Binding StorageUsedPercent}" />
                </StackPanel>
            </Grid>
        </DataTemplate>
        """);
}
