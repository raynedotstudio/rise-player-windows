using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.DeviceSupport;

internal sealed partial class AppleDeviceDetailsPage : UserControl
{
    // The wallpaper behind the hero, like an album page's cover: 2.5 times the hero's height, faded into the page colour.
    private const double HeroMinHeight = 240;
    private const double HeroBackdropScale = 2.5;
    private const int WallpaperDecodeWidth = 1920;
    private const double StorageBarHeight = 16;
    private const double StorageBarCornerRadius = 4;

    private readonly AppleDeviceDetailsViewModel viewModel;
    private readonly ProgressRing loadingRing;
    private readonly Grid contentRoot;
    private readonly Grid heroWallpaperGrid;
    private readonly Image heroWallpaperImage;
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle heroFadeRect;
    private readonly SolidColorBrush pageTint = new(Colors.Transparent);
    private readonly Image heroImage;
    private readonly FontIcon heroGlyph;
    private readonly Border artFrame;
    private readonly Brush? cardBackgroundBrush;
    private readonly Brush? cardBorderBrush;
    private readonly TextBlock titleText;
    private readonly TextBlock typeText;
    private readonly Button versionButton;
    private readonly TextBlock versionText;
    private readonly Border batteryBadge;
    private readonly FontIcon batteryGlyph;
    private readonly TextBlock batteryText;
    private readonly Button checkUpdatesBtn;
    private readonly Button restoreBtn;
    private readonly Button ejectBtn;
    private readonly TextBlock restoreLabel;
    private readonly MenuFlyoutItem playMenuItem;
    private readonly MenuFlyoutItem shuffleMenuItem;
    private readonly StackPanel firmwarePanel;
    private readonly TextBlock firmwareStatusText;
    private readonly ProgressBar firmwareProgressBar;
    private readonly Border storageCard;
    private readonly TextBlock storageSummaryText;
    private readonly Grid storageBar;
    private readonly FlowWrapPanel storageLegend;
    private readonly Segmented categorySwitch;
    private readonly SegmentedItem appsSegmentItem;
    private readonly TabViewState[] tabs;
    private readonly TabViewState appsTab;
    private AppleAppFilesViewModel? appFiles;
    private AppleAppFilesView? appFilesView;
    private bool tabsNeedRebind = true;
    private Windows.UI.Color? pageColour;
    private string? shownWallpaperPath;

    public AppleDeviceDetailsPage(AppleDeviceDetailsViewModel viewModel)
    {
        this.viewModel = viewModel;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var root = new Grid { Margin = new Thickness(-56, -56, -56, 0), Background = pageTint };

        loadingRing = new ProgressRing
        {
            Width = 48,
            Height = 48,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsActive = true,
        };
        root.Children.Add(loadingRing);

        contentRoot = new Grid { Visibility = Visibility.Collapsed };
        contentRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        heroWallpaperImage = new Image { Opacity = 0.3, Stretch = Stretch.UniformToFill };
        heroFadeRect = new Microsoft.UI.Xaml.Shapes.Rectangle();
        UpdateWallpaperFade();
        heroWallpaperGrid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Top,
            Height = HeroMinHeight * HeroBackdropScale,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Children = { heroWallpaperImage, heroFadeRect },
        };
        Grid.SetRowSpan(heroWallpaperGrid, 2);
        contentRoot.Children.Add(heroWallpaperGrid);
        ActualThemeChanged += (_, _) => _ = ApplyWallpaperColoursAsync();

        // The hero follows CollectionDetailsPage: artwork, then title, subtitle, a stats line with badges, and commands.
        var hero = new Grid { MinHeight = HeroMinHeight };
        hero.SizeChanged += (_, e) => heroWallpaperGrid.Height = Math.Max(HeroMinHeight, e.NewSize.Height) * HeroBackdropScale;
        var heroGrid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(56, 0, 56, 0),
            ColumnSpacing = 24,
        };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        heroImage = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        heroGlyph = new FontIcon { FontSize = 64, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        cardBackgroundBrush = Resource<Brush>("SolidBackgroundFillColorSecondaryBrush");
        cardBorderBrush = Resource<Brush>("ControlStrokeColorSecondaryBrush");
        artFrame = new Border
        {
            Width = 180,
            Height = 180,
            Padding = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(8),
            Background = cardBackgroundBrush,
            BorderBrush = cardBorderBrush,
            BorderThickness = new Thickness(1),
            Child = new Grid { Children = { heroGlyph, heroImage } },
        };
        heroGrid.Children.Add(artFrame);

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 12 };
        titleText = new TextBlock { Style = Resource<Style>("TitleLargeTextBlockStyle"), TextWrapping = TextWrapping.NoWrap };
        var renameInlineBtn = WithStyle(new Button
        {
            Content = new FontIcon { FontSize = 14, Glyph = "\uE8AC" },
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
        }, "SubtleButtonStyle");
        ToolTipService.SetToolTip(renameInlineBtn, ResourceStrings.Get("AppleDevice_Rename"));
        renameInlineBtn.Click += (_, _) => UiTask.Run(OnRenameClickAsync);
        infoStack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new Viewbox { HorizontalAlignment = HorizontalAlignment.Left, StretchDirection = StretchDirection.DownOnly, Child = titleText },
                renameInlineBtn,
            },
        });

        typeText = new TextBlock { Style = Resource<Style>("SubtitleTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        infoStack.Children.Add(typeText);

        // The stats line: the software version, which shows its build number when clicked as in iOS Settings, and the battery.
        versionText = new TextBlock { Style = Resource<Style>("BodyTextBlockStyle") };
        versionButton = WithStyle(new Button
        {
            Content = versionText,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(-6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        }, "SubtleButtonStyle");
        ToolTipService.SetToolTip(versionButton, ResourceStrings.Get("AppleDevice_ShowBuildNumber"));
        versionButton.Click += (_, _) => viewModel.ToggleBuildNumber();
        batteryGlyph = new FontIcon { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        batteryText = new TextBlock { Style = Resource<Style>("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
        batteryBadge = new Border
        {
            Height = 24,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Resource<Brush>("SubtleFillColorSecondaryBrush"),
            BorderBrush = Resource<Brush>("ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { batteryGlyph, batteryText },
            },
        };
        infoStack.Children.Add(new FlowWrapPanel(10, 6) { Children = { versionButton, batteryBadge } });

        checkUpdatesBtn = CreateActionButton("\uE895", ResourceStrings.Get("AppleDevice_CheckForUpdates"), out _, accent: true);
        restoreBtn = CreateActionButton("\uE777", viewModel.RestoreButtonLabel, out restoreLabel);
        ejectBtn = CreateActionButton("\uF847", ResourceStrings.Get("Devices_Eject"), out _);
        checkUpdatesBtn.Click += (_, _) => UiTask.Run(OnCheckUpdatesClickAsync);
        restoreBtn.Click += (_, _) => UiTask.Run(OnRestoreClickAsync);
        ejectBtn.Command = viewModel.EjectCommand;

        var renameMenuItem = new MenuFlyoutItem { Text = ResourceStrings.Get("AppleDevice_Rename"), Icon = new FontIcon { Glyph = "\uE8AC" } };
        renameMenuItem.Click += (_, _) => UiTask.Run(OnRenameClickAsync);
        playMenuItem = CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_Play"), "\uE768", viewModel.PlayAllMusicCommand);
        shuffleMenuItem = CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_Shuffle"), "\uE8B1", viewModel.ShuffleMusicCommand);
        var moreBtn = new DropDownButton
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 16 },
            Flyout = new MenuFlyout
            {
                Items =
                {
                    playMenuItem,
                    shuffleMenuItem,
                    new MenuFlyoutSeparator(),
                    renameMenuItem,
                    CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_ShowInExplorer"), "\uEC50", viewModel.OpenInExplorerCommand),
                },
            },
        };
        ToolTipService.SetToolTip(moreBtn, ResourceStrings.Get("AppleDevice_More"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(moreBtn, ResourceStrings.Get("AppleDevice_More"));
        infoStack.Children.Add(new FlowWrapPanel(8, 8) { Children = { checkUpdatesBtn, restoreBtn, ejectBtn, moreBtn } });

        // Firmware progress sits under the commands, as a CD rip's does on an album page.
        firmwareProgressBar = new ProgressBar { Width = 220, Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        firmwareStatusText = new TextBlock
        {
            Style = Resource<Style>("BodyTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var cancelFirmwareBtn = new HyperlinkButton
        {
            Content = ResourceStrings.Get("AppleDevice_Cancel"),
            Command = viewModel.CancelFirmwareOperationCommand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        firmwarePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Visibility = Visibility.Collapsed,
            Children = { firmwareProgressBar, firmwareStatusText, cancelFirmwareBtn },
        };
        infoStack.Children.Add(firmwarePanel);
        Grid.SetColumn(infoStack, 1);
        heroGrid.Children.Add(infoStack);
        hero.Children.Add(heroGrid);

        categorySwitch = new Segmented
        {
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(56, 16, 56, 12),
        };
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_General"), Tag = "General" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Music"), Tag = "Music" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Movies"), Tag = "Movies" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_TvShows"), Tag = "TvShows" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Photos"), Tag = "Photos" });
        appsSegmentItem = new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Apps"), Tag = "Apps" };
        categorySwitch.Items.Add(appsSegmentItem);
        categorySwitch.SelectionChanged += (_, _) => UpdateTabVisibility();

        var headerStack = new StackPanel { Spacing = 16, Children = { hero, categorySwitch } };
        contentRoot.Children.Add(headerStack);

        // Storage gets its own card at the top of General: a full-height bar with a legend, as Windows Settings shows it.
        storageSummaryText = new TextBlock
        {
            Style = Resource<Style>("BodyTextBlockStyle"),
            Foreground = Resource<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        storageBar = new Grid { Height = StorageBarHeight, ColumnSpacing = 2 };
        storageLegend = new FlowWrapPanel(24, 8);
        storageCard = new Border
        {
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            Background = Resource<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Resource<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new Grid
                    {
                        ColumnSpacing = 12,
                        ColumnDefinitions =
                        {
                            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                            new ColumnDefinition { Width = GridLength.Auto },
                        },
                        Children =
                        {
                            new TextBlock { Text = ResourceStrings.Get("AppleDevice_Detail_Storage"), Style = Resource<Style>("BodyStrongTextBlockStyle") },
                            SetColumn(storageSummaryText, 1),
                        },
                    },
                    storageBar,
                    storageLegend,
                },
            },
        };

        tabs =
        [
            BuildListTab(() => viewModel.DetailItems, () => viewModel.DetailItems.Count, CreateDetailRowTemplate(), "\uE946", ResourceStrings.Get("AppleDevice_Empty_Details_Title"), ResourceStrings.Get("AppleDevice_Empty_Details_Message"), null),
            BuildListTab(() => viewModel.MusicItems, () => viewModel.MusicItems.Count, CreateMediaRowTemplate(), "\uEC4F", ResourceStrings.Get("AppleDevice_Empty_Music_Title"), ResourceStrings.Get("AppleDevice_Empty_Music_Message"), OnMediaItemClick),
            BuildListTab(() => viewModel.MovieItems, () => viewModel.MovieItems.Count, CreateMediaRowTemplate(), "\uE8B2", ResourceStrings.Get("AppleDevice_Empty_Movies_Title"), ResourceStrings.Get("AppleDevice_Empty_Movies_Message"), OnMediaItemClick),
            BuildListTab(() => viewModel.TvShowItems, () => viewModel.TvShowItems.Count, CreateMediaRowTemplate(), "\uE7F4", ResourceStrings.Get("AppleDevice_Empty_TvShows_Title"), ResourceStrings.Get("AppleDevice_Empty_TvShows_Message"), OnMediaItemClick),
            BuildPhotosTab(),
            BuildListTab(() => viewModel.AppItems, () => viewModel.AppItems.Count, CreateAppRowTemplate(), "\uE74C", ResourceStrings.Get("AppleDevice_Empty_Apps_Title"), ResourceStrings.Get("AppleDevice_Empty_Apps_Message"), OnAppItemClick),
        ];
        appsTab = tabs[5];
        appsTab.List.ContainerContentChanging += OnAppContainerContentChanging;
        var detailsList = (ListView)tabs[0].List;
        detailsList.Header = storageCard;
        detailsList.AddHandler(TappedEvent, new TappedEventHandler(OnDetailsTapped), handledEventsToo: true);

        var tabHost = new Grid { Margin = new Thickness(56, 0, 56, 24) };
        foreach (var tab in tabs)
            tabHost.Children.Add(tab.Container);
        Grid.SetRow(tabHost, 1);
        contentRoot.Children.Add(tabHost);

        root.Children.Add(contentRoot);
        Content = root;

        viewModel.StateChanged += (_, _) => SyncState();
        Loaded += (_, _) =>
        {
            _ = viewModel.LoadAsync();
            // The hub clears the window tint when another page is shown, so a return to this page takes it again.
            _ = ApplyWallpaperColoursAsync();
        };
        Unloaded += (_, _) =>
        {
            CloseAppFiles();
            viewModel.Dispose();
        };
    }

    private void SyncState()
    {
        loadingRing.IsActive = viewModel.IsLoading;
        loadingRing.Visibility = viewModel.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        contentRoot.Visibility = viewModel.IsLoading ? Visibility.Collapsed : Visibility.Visible;

        titleText.Text = viewModel.DeviceName;
        typeText.Text = viewModel.DeviceType;
        UpdateWallpaperBackdrop();

        versionText.Text = viewModel.SoftwareVersionText;
        versionButton.Visibility = viewModel.SoftwareVersionText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        versionButton.IsHitTestVisible = viewModel.HasBuildNumber;
        batteryBadge.Visibility = viewModel.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        batteryGlyph.Glyph = viewModel.BatteryGlyph;
        batteryText.Text = viewModel.BatteryText;

        storageCard.Visibility = viewModel.HasStorage ? Visibility.Visible : Visibility.Collapsed;
        storageSummaryText.Text = viewModel.StorageSummary;
        RebuildStorageBar(viewModel.StorageSegments);

        var hasImage = viewModel.DeviceIconBitmap is not null;
        heroImage.Source = viewModel.DeviceIconBitmap;
        heroImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        heroGlyph.Glyph = viewModel.FallbackGlyph;
        heroGlyph.Visibility = hasImage ? Visibility.Collapsed : Visibility.Visible;

        artFrame.Background = hasImage ? null : cardBackgroundBrush;
        artFrame.BorderBrush = hasImage ? null : cardBorderBrush;
        artFrame.BorderThickness = hasImage ? new Thickness(0) : new Thickness(1);
        artFrame.Padding = hasImage ? new Thickness(0) : new Thickness(16);

        restoreLabel.Text = viewModel.RestoreButtonLabel;
        checkUpdatesBtn.IsEnabled = !viewModel.IsFirmwareBusy;
        restoreBtn.IsEnabled = !viewModel.IsFirmwareBusy;
        ejectBtn.IsEnabled = !viewModel.IsFirmwareBusy;
        playMenuItem.IsEnabled = viewModel.HasMusic;
        shuffleMenuItem.IsEnabled = viewModel.HasMusic;
        appsSegmentItem.Visibility = viewModel.IsIosDevice ? Visibility.Visible : Visibility.Collapsed;
        if (!viewModel.IsIosDevice && categorySwitch.SelectedIndex == 5)
            categorySwitch.SelectedIndex = 0;

        firmwarePanel.Visibility = viewModel.IsFirmwareBusy ? Visibility.Visible : Visibility.Collapsed;
        firmwareStatusText.Text = viewModel.FirmwareStatusText;
        firmwareProgressBar.IsIndeterminate = viewModel.IsFirmwareProgressIndeterminate;
        firmwareProgressBar.Value = viewModel.FirmwareProgressPercent;

        if (viewModel.IsLoading)
        {
            tabsNeedRebind = true;
        }
        else if (tabsNeedRebind)
        {
            tabsNeedRebind = false;
            CloseAppFiles();
            foreach (var tab in tabs)
            {
                tab.IsPopulated = false;
                tab.List.ItemsSource = null;
            }
        }

        UpdateTabVisibility();
    }

    private void OnDetailsTapped(object sender, TappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is AppleDeviceDetailRow { IsSoftwareVersion: true })
            viewModel.ToggleBuildNumber();
    }

    // Only apps that share files with computers can be opened, as in iTunes File Sharing; the rest are shown dimmed.
    private static void OnAppContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.ItemContainer is ListViewItem item && args.Item is AppleDeviceAppItem app)
            item.IsEnabled = app.SharesFiles;
    }

    // An app that shares files opens its Documents folder in place of the list.
    private void OnAppItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AppleDeviceAppItem { SharesFiles: true } app) return;

        CloseAppFiles();
        appFiles = viewModel.CreateAppFiles(app);
        appFilesView = new AppleAppFilesView(appFiles);
        appFilesView.CloseRequested += (_, _) => CloseAppFiles();
        appsTab.List.Visibility = Visibility.Collapsed;
        appsTab.Container.Children.Add(appFilesView);
        _ = appFiles.RefreshAsync();
    }

    private void CloseAppFiles()
    {
        if (appFilesView is not null)
            appsTab.Container.Children.Remove(appFilesView);
        appFiles?.Dispose();
        appFiles = null;
        appFilesView = null;
        appsTab.List.Visibility = Visibility.Visible;
    }

    private async Task OnRenameClickAsync()
    {
        if (XamlRoot is null) return;
        var box = new TextBox
        {
            Text = viewModel.DeviceName,
            PlaceholderText = ResourceStrings.Get("AppleDevice_RenamePlaceholder"),
            SelectionStart = 0,
            SelectionLength = viewModel.DeviceName.Length,
        };
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ResourceStrings.Get("AppleDevice_RenameTitle"),
            Content = box,
            PrimaryButtonText = ResourceStrings.Get("AppleDevice_RenameSave"),
            CloseButtonText = ResourceStrings.Get("AppleDevice_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dlg.ShowInAppThemeAsync() == ContentDialogResult.Primary)
            await viewModel.RenameDeviceAsync(box.Text);
    }

    private void UpdateWallpaperBackdrop()
    {
        var path = viewModel.WallpaperPath;
        if (path == shownWallpaperPath) return;
        shownWallpaperPath = path;

        heroWallpaperImage.Source = path is null ? null : new BitmapImage(new Uri(path)) { DecodePixelWidth = WallpaperDecodeWidth };
        heroWallpaperGrid.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        _ = ApplyWallpaperColoursAsync();
    }

    // Takes the wallpaper's colour for the page and window, as an album page takes its cover's. The player picks the
    // shade for the current theme, so this runs again when the theme changes.
    private async Task ApplyWallpaperColoursAsync()
    {
        var path = viewModel.WallpaperPath;
        var colour = await viewModel.ApplyWallpaperPageColourAsync();
        if (!IsLoaded || path != viewModel.WallpaperPath) return;

        pageColour = colour;
        FadePageTint(colour ?? Colors.Transparent);
        UpdateWallpaperFade();
    }

    private void FadePageTint(Windows.UI.Color to)
    {
        var animation = new ColorAnimation
        {
            From = pageTint.Color,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, pageTint);
        Storyboard.SetTargetProperty(animation, "Color");
        new Storyboard { Children = { animation } }.Begin();
    }

    // Fades the wallpaper into the page colour so the title stays readable, or into the theme background without one.
    private void UpdateWallpaperFade()
    {
        var bgColor = pageColour
            ?? (Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] is SolidColorBrush scb
                ? scb.Color
                : (ActualTheme == ElementTheme.Light ? Colors.White : Windows.UI.Color.FromArgb(255, 32, 32, 32)));
        heroFadeRect.Fill = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0, bgColor.R, bgColor.G, bgColor.B), Offset = 0.0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(190, bgColor.R, bgColor.G, bgColor.B), Offset = 0.7 },
                new GradientStop { Color = bgColor, Offset = 1.0 },
            },
        };
    }

    // Each category is a slice of a full-height bar with rounded outer ends, and an entry in the legend below it.
    private void RebuildStorageBar(IReadOnlyList<AppleDeviceStorageSegment> segments)
    {
        storageBar.Children.Clear();
        storageBar.ColumnDefinitions.Clear();
        storageLegend.Children.Clear();
        var freeBrush = Resource<Brush>("ControlStrongFillColorDisabledBrush");

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var fill = segment.IsFree ? freeBrush : new SolidColorBrush(segment.FillColor);
            storageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(segment.Weight, GridUnitType.Star) });
            var slice = new Border
            {
                Background = fill,
                CornerRadius = new CornerRadius(
                    i == 0 ? StorageBarCornerRadius : 0,
                    i == segments.Count - 1 ? StorageBarCornerRadius : 0,
                    i == segments.Count - 1 ? StorageBarCornerRadius : 0,
                    i == 0 ? StorageBarCornerRadius : 0),
            };
            ToolTipService.SetToolTip(slice, segment.Tooltip);
            storageBar.Children.Add(SetColumn(slice, i));

            storageLegend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = fill, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = segment.Label, Style = Resource<Style>("BodyTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = segment.SizeText,
                        Style = Resource<Style>("BodyTextBlockStyle"),
                        Foreground = Resource<Brush>("TextFillColorSecondaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            });
        }
    }

    private static T SetColumn<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    // A command with an icon and a label, as the album page's commands are.
    private static Button CreateActionButton(string glyph, string label, out TextBlock labelText, bool accent = false)
    {
        labelText = new TextBlock { Text = label };
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = glyph, FontSize = 16 }, labelText },
            },
        };
        return accent ? WithStyle(button, "AccentButtonStyle") : button;
    }

    // Applies one of WinUI's named styles. A button is never given a null Style: that would replace the implicit
    // Fluent style with the framework's legacy template.
    private static T WithStyle<T>(T control, string styleKey) where T : Control
    {
        if (Resource<Style>(styleKey) is { } style)
            control.Style = style;
        return control;
    }

    private static T? Resource<T>(string key) where T : class =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as T : null;

    private static MenuFlyoutItem CreateMenuFlyoutItem(string text, string glyph, System.Windows.Input.ICommand command) => new()
    {
        Text = text,
        Icon = new FontIcon { Glyph = glyph },
        Command = command,
    };
}
