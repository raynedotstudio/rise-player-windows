using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Rise.DeviceSupport;

internal sealed class AppleDeviceDetailsPage : UserControl
{
    private sealed class TabViewState(Grid container, ListViewBase list, Grid empty, ProgressRing ring, Func<object> sourceProvider, Func<int> countProvider)
    {
        public Grid Container { get; } = container;
        public ListViewBase List { get; } = list;
        public Grid Empty { get; } = empty;
        public ProgressRing Ring { get; } = ring;
        public Func<object> SourceProvider { get; } = sourceProvider;
        public Func<int> CountProvider { get; } = countProvider;
        public bool IsPopulated { get; set; }
        public bool IsBinding { get; set; }
    }

    private readonly AppleDeviceDetailsViewModel viewModel;
    private readonly ProgressRing loadingRing;
    private readonly Grid contentRoot;
    private readonly Grid heroWallpaperGrid;
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle heroDefaultBackdrop;
    private readonly Image heroWallpaperImage;
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle heroFadeRect;
    private readonly Image heroImage;
    private readonly FontIcon heroGlyph;
    private readonly Border artFrame;
    private readonly Brush? cardBackgroundBrush;
    private readonly Brush? cardBorderBrush;
    private readonly TextBlock titleText;
    private readonly TextBlock typeText;
    private readonly StackPanel batteryPanel;
    private readonly FontIcon batteryGlyph;
    private readonly TextBlock batteryText;
    private readonly StackPanel storagePanel;
    private readonly TextBlock storageTextBlock;
    private readonly Grid storageSegmentsGrid;
    private readonly Button checkUpdatesBtn;
    private readonly Button restoreBtn;
    private readonly Button ejectBtn;
    private readonly MenuFlyoutItem playMenuItem;
    private readonly MenuFlyoutItem shuffleMenuItem;
    private readonly StackPanel firmwarePanel;
    private readonly TextBlock firmwareStatusText;
    private readonly ProgressBar firmwareProgressBar;
    private readonly Segmented categorySwitch;
    private readonly SegmentedItem appsSegmentItem;
    private readonly TabViewState[] tabs;
    private bool tabsNeedRebind = true;

    public AppleDeviceDetailsPage(AppleDeviceDetailsViewModel viewModel)
    {
        this.viewModel = viewModel;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var root = new Grid { Margin = new Thickness(-56, -56, -56, 0) };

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

        heroDefaultBackdrop = new Microsoft.UI.Xaml.Shapes.Rectangle { Opacity = 0.35, Visibility = Visibility.Collapsed };
        heroWallpaperImage = new Image { Opacity = 0.28, Stretch = Stretch.UniformToFill };
        heroFadeRect = new Microsoft.UI.Xaml.Shapes.Rectangle();
        UpdateWallpaperFade();
        heroWallpaperGrid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Top,
            Height = 440,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Children = { heroDefaultBackdrop, heroWallpaperImage, heroFadeRect },
        };
        Grid.SetRowSpan(heroWallpaperGrid, 2);
        contentRoot.Children.Add(heroWallpaperGrid);
        ActualThemeChanged += (_, _) => UpdateWallpaperFade();

        var headerStack = new StackPanel { Spacing = 16 };

        // Hero header matching AlbumDetailsPage
        var hero = new Grid { MinHeight = 240 };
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
        cardBackgroundBrush = Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"] as Brush;
        cardBorderBrush = Application.Current.Resources["ControlStrokeColorSecondaryBrush"] as Brush;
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
        Grid.SetColumn(artFrame, 0);
        heroGrid.Children.Add(artFrame);

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        titleText = new TextBlock
        {
            Style = Application.Current.Resources["TitleLargeTextBlockStyle"] as Style,
            TextWrapping = TextWrapping.NoWrap,
        };
        var renameInlineBtn = new Button
        {
            Content = new FontIcon { FontSize = 14, Glyph = "\uE8AC" },
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleObj) && subtleObj is Style subtleStyle)
            renameInlineBtn.Style = subtleStyle;
        ToolTipService.SetToolTip(renameInlineBtn, ResourceStrings.Get("AppleDevice_Rename"));
        renameInlineBtn.Click += async (_, _) => await OnRenameClickAsync();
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

        typeText = new TextBlock
        {
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        batteryGlyph = new FontIcon { FontSize = 14, Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush };
        batteryText = new TextBlock
        {
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        batteryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Visibility = Visibility.Collapsed,
            Children = { batteryGlyph, batteryText },
        };
        infoStack.Children.Add(new FlowWrapPanel(12, 4)
        {
            Children = { typeText, batteryPanel },
        });

        storageTextBlock = new TextBlock
        {
            Text = viewModel.StorageText,
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
        };
        storageSegmentsGrid = new Grid
        {
            ColumnSpacing = 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        storagePanel = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = viewModel.HasStorage ? Visibility.Visible : Visibility.Collapsed,
            Children = { storageTextBlock, storageSegmentsGrid },
        };
        infoStack.Children.Add(storagePanel);

        checkUpdatesBtn = CreateTextActionButton(ResourceStrings.Get("AppleDevice_CheckForUpdates"), accent: true);
        restoreBtn = CreateTextActionButton(viewModel.RestoreButtonLabel, accent: false);
        checkUpdatesBtn.Click += async (_, _) => await OnCheckUpdatesClickAsync();
        restoreBtn.Click += async (_, _) => await OnRestoreClickAsync();

        ejectBtn = CreateIconActionButton("\uF847", ResourceStrings.Get("Devices_Eject"), viewModel.EjectCommand, subtle: false);

        var renameMenuItem = new MenuFlyoutItem
        {
            Text = ResourceStrings.Get("AppleDevice_Rename"),
            Icon = new FontIcon { Glyph = "\uE8AC" },
        };
        renameMenuItem.Click += async (_, _) => await OnRenameClickAsync();
        var showInExplorerItem = CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_ShowInExplorer"), "\uEC50", viewModel.OpenInExplorerCommand);
        playMenuItem = CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_Play"), "\uE768", viewModel.PlayAllMusicCommand);
        shuffleMenuItem = CreateMenuFlyoutItem(ResourceStrings.Get("AppleDevice_Shuffle"), "\uE8B1", viewModel.ShuffleMusicCommand);

        var moreFlyout = new MenuFlyout
        {
            Items = { renameMenuItem, showInExplorerItem, playMenuItem, shuffleMenuItem },
        };
        var moreBtn = CreateIconActionButton("\uE712", ResourceStrings.Get("AppleDevice_More"), command: null, subtle: true);
        moreBtn.Flyout = moreFlyout;

        var actionsBar = new FlowWrapPanel(8, 8)
        {
            Margin = new Thickness(0, 4, 0, 0),
            Children = { checkUpdatesBtn, restoreBtn, ejectBtn, moreBtn },
        };
        infoStack.Children.Add(actionsBar);

        firmwareStatusText = new TextBlock
        {
            Style = Application.Current.Resources["CaptionTextBlockStyle"] as Style,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        firmwareProgressBar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100 };
        var cancelFirmwareBtn = new Button
        {
            Content = ResourceStrings.Get("AppleDevice_Cancel"),
            Command = viewModel.CancelFirmwareOperationCommand,
            Padding = new Thickness(10, 4, 10, 4),
        };
        firmwarePanel = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Spacing = 4,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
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
                    Children = { firmwareStatusText, SetColumn(cancelFirmwareBtn, 1) },
                },
                firmwareProgressBar,
            },
        };
        infoStack.Children.Add(firmwarePanel);
        Grid.SetColumn(infoStack, 1);
        heroGrid.Children.Add(infoStack);
        hero.Children.Add(heroGrid);
        headerStack.Children.Add(hero);

        // Content & Segmented tabs
        categorySwitch = new Segmented
        {
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(56, 0, 56, 12),
        };
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_General"), Tag = "General" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Music"), Tag = "Music" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Movies"), Tag = "Movies" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_TvShows"), Tag = "TvShows" });
        categorySwitch.Items.Add(new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Photos"), Tag = "Photos" });
        appsSegmentItem = new SegmentedItem { Content = ResourceStrings.Get("AppleDevice_Tab_Apps"), Tag = "Apps" };
        categorySwitch.Items.Add(appsSegmentItem);
        categorySwitch.SelectionChanged += (_, _) => UpdateTabVisibility();
        headerStack.Children.Add(categorySwitch);

        Grid.SetRow(headerStack, 0);
        contentRoot.Children.Add(headerStack);

        tabs =
        [
            BuildListTab(() => viewModel.DetailItems, () => viewModel.DetailItems.Count, CreateDetailRowTemplate(), "\uE946", ResourceStrings.Get("AppleDevice_Empty_Details_Title"), ResourceStrings.Get("AppleDevice_Empty_Details_Message"), null),
            BuildListTab(() => viewModel.MusicItems, () => viewModel.MusicItems.Count, CreateMediaRowTemplate(), "\uEC4F", ResourceStrings.Get("AppleDevice_Empty_Music_Title"), ResourceStrings.Get("AppleDevice_Empty_Music_Message"), OnMediaItemClick),
            BuildListTab(() => viewModel.MovieItems, () => viewModel.MovieItems.Count, CreateMediaRowTemplate(), "\uE8B2", ResourceStrings.Get("AppleDevice_Empty_Movies_Title"), ResourceStrings.Get("AppleDevice_Empty_Movies_Message"), OnMediaItemClick),
            BuildListTab(() => viewModel.TvShowItems, () => viewModel.TvShowItems.Count, CreateMediaRowTemplate(), "\uE7F4", ResourceStrings.Get("AppleDevice_Empty_TvShows_Title"), ResourceStrings.Get("AppleDevice_Empty_TvShows_Message"), OnMediaItemClick),
            BuildPhotosTab(),
            BuildListTab(() => viewModel.AppItems, () => viewModel.AppItems.Count, CreateAppRowTemplate(), "\uE74C", ResourceStrings.Get("AppleDevice_Empty_Apps_Title"), ResourceStrings.Get("AppleDevice_Empty_Apps_Message"), null),
        ];

        var tabHost = new Grid { Margin = new Thickness(56, 0, 56, 24) };
        foreach (var tab in tabs)
            tabHost.Children.Add(tab.Container);
        Grid.SetRow(tabHost, 1);
        contentRoot.Children.Add(tabHost);

        root.Children.Add(contentRoot);
        Content = root;

        viewModel.StateChanged += (_, _) => SyncState();
        Loaded += (_, _) => _ = viewModel.LoadAsync();
        Unloaded += (_, _) => viewModel.Dispose();
    }

    private void SyncState()
    {
        loadingRing.IsActive = viewModel.IsLoading;
        loadingRing.Visibility = viewModel.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        contentRoot.Visibility = viewModel.IsLoading ? Visibility.Collapsed : Visibility.Visible;

        titleText.Text = viewModel.DeviceName;
        typeText.Text = viewModel.DeviceType;
        UpdateWallpaperBackdrop();

        batteryPanel.Visibility = viewModel.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        batteryGlyph.Glyph = viewModel.BatteryGlyph;
        batteryText.Text = viewModel.BatteryText;

        storagePanel.Visibility = viewModel.HasStorage ? Visibility.Visible : Visibility.Collapsed;
        storageTextBlock.Text = viewModel.StorageText;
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

        restoreBtn.Content = viewModel.RestoreButtonLabel;
        checkUpdatesBtn.IsEnabled = !viewModel.IsFirmwareBusy;
        restoreBtn.IsEnabled = !viewModel.IsFirmwareBusy;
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
            foreach (var tab in tabs)
            {
                tab.IsPopulated = false;
                tab.List.ItemsSource = null;
            }
        }

        UpdateTabVisibility();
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
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            await viewModel.RenameDeviceAsync(box.Text);
    }

    private void UpdateWallpaperBackdrop()
    {
        if (viewModel.HasWallpaper)
        {
            heroWallpaperImage.Source = viewModel.WallpaperBitmap;
            heroWallpaperImage.Visibility = Visibility.Visible;
            heroDefaultBackdrop.Visibility = Visibility.Collapsed;
            heroWallpaperGrid.Visibility = Visibility.Visible;
            return;
        }

        heroWallpaperImage.Source = null;
        heroWallpaperImage.Visibility = Visibility.Collapsed;

        if (!viewModel.IsIosDevice)
        {
            heroDefaultBackdrop.Visibility = Visibility.Collapsed;
            heroWallpaperGrid.Visibility = Visibility.Collapsed;
            return;
        }

        var major = ParseIosMajor(viewModel.CurrentSoftwareVersion);
        var (c1, c2, c3) = major switch
        {
            16 => (Windows.UI.Color.FromArgb(255, 59, 130, 246), Windows.UI.Color.FromArgb(255, 139, 92, 246), Windows.UI.Color.FromArgb(255, 30, 58, 138)),
            17 => (Windows.UI.Color.FromArgb(255, 249, 115, 22), Windows.UI.Color.FromArgb(255, 217, 70, 239), Windows.UI.Color.FromArgb(255, 37, 99, 235)),
            18 => (Windows.UI.Color.FromArgb(255, 20, 184, 166), Windows.UI.Color.FromArgb(255, 99, 102, 241), Windows.UI.Color.FromArgb(255, 168, 85, 247)),
            >= 26 => (Windows.UI.Color.FromArgb(255, 56, 189, 248), Windows.UI.Color.FromArgb(255, 129, 140, 248), Windows.UI.Color.FromArgb(255, 14, 165, 233)),
            _ => (Windows.UI.Color.FromArgb(255, 59, 130, 246), Windows.UI.Color.FromArgb(255, 14, 165, 233), Windows.UI.Color.FromArgb(255, 99, 102, 241)),
        };
        heroDefaultBackdrop.Fill = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0.8),
            GradientStops =
            {
                new GradientStop { Color = c1, Offset = 0.0 },
                new GradientStop { Color = c2, Offset = 0.5 },
                new GradientStop { Color = c3, Offset = 1.0 },
            },
        };
        heroDefaultBackdrop.Visibility = Visibility.Visible;
        heroWallpaperGrid.Visibility = Visibility.Visible;
    }

    private static int ParseIosMajor(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return 0;
        var dot = version.IndexOf('.');
        var part = dot > 0 ? version[..dot] : version;
        return int.TryParse(part, out var m) ? m : 0;
    }

    private void UpdateWallpaperFade()
    {
        var bgColor = Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] is SolidColorBrush scb
            ? scb.Color
            : (ActualTheme == ElementTheme.Light ? Colors.White : Windows.UI.Color.FromArgb(255, 32, 32, 32));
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

    private void RebuildStorageBar(IReadOnlyList<AppleDeviceStorageSegment> segments)
    {
        storageSegmentsGrid.Children.Clear();
        storageSegmentsGrid.ColumnDefinitions.Clear();

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            storageSegmentsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(seg.Weight, GridUnitType.Star) });

            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = seg.IsFree ? 0 : 100,
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (!seg.IsFree)
                bar.Foreground = new SolidColorBrush(seg.FillColor);
            ToolTipService.SetToolTip(bar, seg.Tooltip);
            Grid.SetColumn(bar, i);
            storageSegmentsGrid.Children.Add(bar);
        }
    }

    private void UpdateTabVisibility()
    {
        var idx = categorySwitch.SelectedIndex;
        for (var i = 0; i < tabs.Length; i++)
        {
            var isSelected = i == idx;
            tabs[i].Container.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
            if (isSelected && !viewModel.IsLoading)
                EnsureTabPopulated(tabs[i]);
        }
    }

    private void EnsureTabPopulated(TabViewState tab)
    {
        if (tab.IsPopulated || tab.IsBinding) return;

        if (tab.CountProvider() == 0)
        {
            tab.IsPopulated = true;
            tab.Ring.IsActive = false;
            tab.Ring.Visibility = Visibility.Collapsed;
            tab.Empty.Visibility = Visibility.Visible;
            return;
        }

        tab.IsBinding = true;
        tab.Empty.Visibility = Visibility.Collapsed;
        tab.Ring.IsActive = true;
        tab.Ring.Visibility = Visibility.Visible;

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                tab.List.ItemsSource = tab.SourceProvider();
                tab.IsPopulated = true;
                tab.Empty.Visibility = tab.CountProvider() == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                tab.IsBinding = false;
                tab.Ring.IsActive = false;
                tab.Ring.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void OnMediaItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppleDeviceMediaItem item)
            viewModel.OpenMediaItemCommand.Execute(item);
    }

    private TabViewState BuildListTab(Func<object> sourceProvider, Func<int> countProvider, DataTemplate template, string emptyGlyph, string emptyTitle, string emptyMsg, ItemClickEventHandler? onClick)
    {
        var empty = BuildEmptyState(emptyGlyph, emptyTitle, emptyMsg);
        empty.Visibility = Visibility.Collapsed;
        var ring = new ProgressRing
        {
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var list = new ListView
        {
            ItemTemplate = template,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = onClick is not null,
        };
        if (Application.Current.Resources.TryGetValue("MediaListViewStyle", out var styleObj) && styleObj is Style style)
            list.Style = style;
        list.ContainerContentChanging += OnAlternatingListContainerContentChanging;
        if (onClick is not null)
            list.ItemClick += onClick;

        var container = new Grid { Visibility = Visibility.Collapsed, Children = { empty, list, ring } };
        return new TabViewState(container, list, empty, ring, sourceProvider, countProvider);
    }

    private static void OnAlternatingListContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not ListViewItem item) return;
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        item.CornerRadius = new CornerRadius(4);
        if (args.ItemIndex % 2 == 0)
        {
            item.Background = Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] as Brush;
            item.BorderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush;
            item.BorderThickness = new Thickness(1);
        }
        else
        {
            item.Background = null;
            item.BorderBrush = null;
            item.BorderThickness = new Thickness(0);
        }
    }

    private TabViewState BuildPhotosTab()
    {
        var empty = BuildEmptyState("\uEB9F", ResourceStrings.Get("AppleDevice_Empty_Photos_Title"), ResourceStrings.Get("AppleDevice_Empty_Photos_Message"));
        empty.Visibility = Visibility.Collapsed;
        var ring = new ProgressRing
        {
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var grid = new GridView
        {
            ItemTemplate = CreatePhotoCardTemplate(),
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.None,
        };
        if (Application.Current.Resources.TryGetValue("GridViewItemMediaCardStyle", out var styleObj) && styleObj is Style style)
            grid.ItemContainerStyle = style;
        grid.ContainerContentChanging += OnPhotoContainerContentChanging;
        grid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is AppleDevicePhotoItem photo)
                viewModel.OpenPhotoCommand.Execute(photo);
        };

        var container = new Grid { Visibility = Visibility.Collapsed, Children = { empty, grid, ring } };
        return new TabViewState(container, grid, empty, ring, () => viewModel.PhotoItems, () => viewModel.PhotoItems.Count);
    }

    private static void OnPhotoContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var img = FindDescendant<Image>(args.ItemContainer?.ContentTemplateRoot);
        if (img is null) return;

        if (args.InRecycleQueue)
        {
            img.Source = null;
            return;
        }

        if (args.Phase != 0 || args.Item is not AppleDevicePhotoItem photo)
            return;

        img.Tag = photo;
        if (!string.IsNullOrWhiteSpace(photo.FilePath))
        {
            img.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(photo.FilePath)) { DecodePixelWidth = 160 };
        }
        else if (photo.StorageFile is not null)
        {
            img.Source = null;
            _ = LoadStorageThumbnailAsync(photo, img);
        }
    }

    private static async Task LoadStorageThumbnailAsync(AppleDevicePhotoItem photo, Image target)
    {
        if (photo.StorageFile is null) return;
        try
        {
            using var thumb = await photo.StorageFile.GetThumbnailAsync(ThumbnailMode.PicturesView, 160);
            if (thumb is null || !ReferenceEquals(target.Tag, photo)) return;

            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bmp.SetSourceAsync(thumb);
            if (ReferenceEquals(target.Tag, photo))
                target.Source = bmp;
        }
        catch { }
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) return null;
        if (root is T match) return match;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    private async Task OnCheckUpdatesClickAsync()
    {
        if (IsShiftPressed())
        {
            var ipsw = await PickIpswFileAsync();
            if (ipsw is null) return;

            var ok = await ConfirmAsync(
                "Update Device",
                $"Update {viewModel.DeviceName} using \"{Path.GetFileName(ipsw)}\"? Your data and settings will be preserved.",
                "Update");
            if (ok)
                await viewModel.RunFirmwareAsync(ipsw, eraseRestore: false);
            return;
        }

        if (!viewModel.IsIosDevice)
        {
            var versionSuffix = string.IsNullOrWhiteSpace(viewModel.CurrentSoftwareVersion)
                ? string.Empty
                : $" ({viewModel.CurrentSoftwareVersion})";
            await ShowMessageAsync(
                "Software is Up to Date",
                $"{viewModel.DeviceName} is running the latest software version{versionSuffix}.");
            return;
        }

        if (string.IsNullOrWhiteSpace(viewModel.ProductType))
        {
            await ShowMessageAsync("Check for Updates", "Could not read the device's model identifier (ProductType).");
            return;
        }

        var info = await viewModel.CheckForUpdatesAsync();
        if (info is null) return;

        if (!info.IsUpdateAvailable)
        {
            var current = string.IsNullOrWhiteSpace(viewModel.CurrentSoftwareVersion) ? info.LatestVersion : viewModel.CurrentSoftwareVersion;
            await ShowMessageAsync("Software is Up to Date", $"{viewModel.DeviceName} is running the latest signed version ({current}).");
            return;
        }

        var sizeText = info.FileSizeBytes > 0 ? $" ({info.FileSizeBytes / (1024.0 * 1024.0 * 1024.0):F2} GB)" : string.Empty;
        var download = await ConfirmAsync(
            "Software Update Available",
            $"Version {info.LatestVersion} (build {info.BuildId}){sizeText} is available for {viewModel.DeviceName}. Download and update now?",
            "Download and Update");
        if (download)
            await viewModel.DownloadAndUpdateAsync(info);
    }

    private async Task OnRestoreClickAsync()
    {
        if (IsShiftPressed())
        {
            var ipsw = await PickIpswFileAsync();
            if (ipsw is null) return;

            var ok = await ConfirmAsync(
                "Restore Device",
                $"Restore {viewModel.DeviceName} using \"{Path.GetFileName(ipsw)}\"? All media and data on this device will be erased.",
                "Restore");
            if (ok)
                await viewModel.RunFirmwareAsync(ipsw, eraseRestore: true);
            return;
        }

        var confirmed = await ConfirmAsync(
            "Restore Device",
            $"Are you sure you want to restore {viewModel.DeviceName} to the latest signed firmware? All media and data will be erased.",
            "Restore");
        if (confirmed)
            await viewModel.RunFirmwareAsync(ipswPath: null, eraseRestore: true);
    }

    private static bool IsShiftPressed() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

    private async Task<string?> PickIpswFileAsync()
    {
        if (XamlRoot?.ContentIslandEnvironment is null)
            return null;

        var hwnd = Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            FileTypeFilter = { ".ipsw" },
        };
        InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primaryButtonText)
    {
        if (XamlRoot is null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = ResourceStrings.Get("AppleDevice_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        if (XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    private static T SetColumn<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    private static Button CreateTextActionButton(string label, bool accent)
    {
        var btn = new Button { Content = label };
        if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var styleObj) && styleObj is Style style)
            btn.Style = style;
        return btn;
    }

    private static Button CreateIconActionButton(string glyph, string tooltip, System.Windows.Input.ICommand? command, bool subtle)
    {
        var btn = new Button
        {
            Command = command,
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
        };
        ToolTipService.SetToolTip(btn, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tooltip);
        if (subtle && Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var styleObj) && styleObj is Style style)
            btn.Style = style;
        return btn;
    }

    private static MenuFlyoutItem CreateMenuFlyoutItem(string text, string glyph, System.Windows.Input.ICommand command) => new()
    {
        Text = text,
        Icon = new FontIcon { Glyph = glyph },
        Command = command,
    };

    private static Grid BuildEmptyState(string glyph, string title, string message) => new()
    {
        MinHeight = 240,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 64, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = title, Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = message, Style = Application.Current.Resources["BodyTextBlockStyle"] as Style, Opacity = 0.7, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                },
            },
        },
    };

    private static DataTemplate CreateDetailRowTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="12,10" ColumnSpacing="16" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="180" />
                    <ColumnDefinition Width="*" />
                </Grid.ColumnDefinitions>
                <TextBlock Text="{Binding Label}" Style="{ThemeResource BodyTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" VerticalAlignment="Center" />
                <StackPanel Grid.Column="1" Spacing="6" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Value}" Style="{ThemeResource BodyStrongTextBlockStyle}" IsTextSelectionEnabled="True" TextWrapping="Wrap" />
                    <ProgressBar Height="4" Minimum="0" Maximum="100" Value="{Binding ProgressValue}" Visibility="{Binding ProgressVisibility}" MaxWidth="320" HorizontalAlignment="Left" />
                </StackPanel>
            </Grid>
        </DataTemplate>
        """);

    private static DataTemplate CreateMediaRowTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="12,10" ColumnSpacing="12" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <StackPanel VerticalAlignment="Center" Spacing="2">
                    <TextBlock Text="{Binding Title}" Style="{ThemeResource BodyStrongTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <TextBlock Text="{Binding Subtitle}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                </StackPanel>
                <TextBlock Grid.Column="1" VerticalAlignment="Center" Text="{Binding DurationText}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorTertiaryBrush}" />
            </Grid>
        </DataTemplate>
        """);

    private static DataTemplate CreateAppRowTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="12,10" ColumnSpacing="12" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*" />
                    <ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <StackPanel VerticalAlignment="Center" Spacing="2">
                    <TextBlock Text="{Binding Name}" Style="{ThemeResource BodyStrongTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <TextBlock Text="{Binding BundleId}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                </StackPanel>
                <TextBlock Grid.Column="1" VerticalAlignment="Center" Text="{Binding Version}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorTertiaryBrush}" />
            </Grid>
        </DataTemplate>
        """);

    private static DataTemplate CreatePhotoCardTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Width="168" Padding="4" RowSpacing="6" Background="Transparent">
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto" />
                    <RowDefinition Height="Auto" />
                </Grid.RowDefinitions>
                <Border Width="160" Height="120" CornerRadius="6" BorderThickness="1"
                        BorderBrush="{ThemeResource ControlStrokeColorSecondaryBrush}"
                        Background="{ThemeResource SolidBackgroundFillColorSecondaryBrush}">
                    <Image Stretch="UniformToFill" />
                </Border>
                <TextBlock Grid.Row="1" Text="{Binding Name}" Style="{ThemeResource CaptionTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" HorizontalAlignment="Center" />
            </Grid>
        </DataTemplate>
        """);

    private sealed class FlowWrapPanel(double horizontalSpacing, double verticalSpacing) : Panel
    {
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
        {
            var maxWidth = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
            double x = 0, y = 0, rowHeight = 0, totalWidth = 0;

            foreach (var child in Children)
            {
                child.Measure(new Windows.Foundation.Size(availableSize.Width, availableSize.Height));
                var desired = child.DesiredSize;
                if (x > 0 && x + desired.Width > maxWidth)
                {
                    totalWidth = Math.Max(totalWidth, x - horizontalSpacing);
                    x = 0;
                    y += rowHeight + verticalSpacing;
                    rowHeight = 0;
                }

                x += desired.Width + horizontalSpacing;
                rowHeight = Math.Max(rowHeight, desired.Height);
            }

            if (x > 0)
                totalWidth = Math.Max(totalWidth, x - horizontalSpacing);

            return new Windows.Foundation.Size(Math.Min(totalWidth, maxWidth), y + rowHeight);
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
        {
            double x = 0, y = 0, rowHeight = 0;
            foreach (var child in Children)
            {
                var desired = child.DesiredSize;
                if (x > 0 && x + desired.Width > finalSize.Width)
                {
                    x = 0;
                    y += rowHeight + verticalSpacing;
                    rowHeight = 0;
                }

                child.Arrange(new Windows.Foundation.Rect(x, y, desired.Width, desired.Height));
                x += desired.Width + horizontalSpacing;
                rowHeight = Math.Max(rowHeight, desired.Height);
            }

            return new Windows.Foundation.Size(finalSize.Width, y + rowHeight);
        }
    }
}
