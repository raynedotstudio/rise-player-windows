using System;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Rise.DeviceSupport;

// The category tabs: their lists, empty states and row templates. A tab is filled the first time it is shown.
internal sealed partial class AppleDeviceDetailsPage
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
        // The switch briefly has no selection (-1) while its template is applied.
        if (idx == Array.IndexOf(tabs, appsTab) && !viewModel.IsLoading)
            _ = viewModel.LoadAppIconsAsync();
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

    private void OnPhotoContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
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
            img.Source = new BitmapImage(new Uri(photo.FilePath)) { DecodePixelWidth = 160 };
        }
        else if (photo.DeviceFile is { } file)
        {
            img.Source = null;
            _ = LoadPictureAsync(photo, file, img);
        }
    }

    private async Task LoadPictureAsync(AppleDevicePhotoItem photo, AppleDeviceFile file, Image target)
    {
        // The card can be given to another photo meanwhile.
        bool IsWanted() => ReferenceEquals(target.Tag, photo);
        try
        {
            if (await viewModel.ReadPictureAsync(file, IsWanted) is not { } data || !IsWanted()) return;

            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            var bmp = new BitmapImage { DecodePixelWidth = 160 };
            await bmp.SetSourceAsync(stream);
            if (IsWanted()) target.Source = bmp;
        }
        catch (Exception ex)
        {
            // Kept broad: a device that is unplugged or a picture Windows cannot show fails in many ways. The card stays empty.
            Debug.WriteLine($"Thumbnail of {photo.Name} could not be read: {ex.Message}");
        }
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

    internal static Grid BuildEmptyState(string glyph, string title, string message) => new()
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
                <TextBlock Grid.Column="1" Text="{Binding Value}" Style="{ThemeResource BodyStrongTextBlockStyle}" IsTextSelectionEnabled="True" TextWrapping="Wrap" VerticalAlignment="Center" />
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

    // The icon sits on a placeholder until it arrives. Apps that share files end in a chevron, as they open.
    private static DataTemplate CreateAppRowTemplate() => (DataTemplate)XamlReader.Load("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="12,8" ColumnSpacing="12" Background="Transparent">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="*" />
                    <ColumnDefinition Width="Auto" />
                    <ColumnDefinition Width="16" />
                </Grid.ColumnDefinitions>
                <Border Width="40" Height="40" CornerRadius="9" Background="{ThemeResource SubtleFillColorSecondaryBrush}" VerticalAlignment="Center">
                    <Grid>
                        <FontIcon Glyph="&#xE74C;" FontSize="18" Foreground="{ThemeResource TextFillColorTertiaryBrush}" />
                        <Image Source="{Binding IconPath}" Stretch="UniformToFill" />
                    </Grid>
                </Border>
                <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2">
                    <TextBlock Text="{Binding Name}" Style="{ThemeResource BodyStrongTextBlockStyle}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                    <TextBlock Text="{Binding BundleId}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" TextWrapping="NoWrap" />
                </StackPanel>
                <TextBlock Grid.Column="2" VerticalAlignment="Center" Text="{Binding Version}" Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorTertiaryBrush}" />
                <FontIcon Grid.Column="3" Glyph="&#xE76C;" FontSize="12" Foreground="{ThemeResource TextFillColorSecondaryBrush}" Visibility="{Binding FilesChevronVisibility}" />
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
}
