using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Rise.Amm;

public sealed class ConvertWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private const int BaseWidth = 420;
    private const int BaseHeight = 560;

    public ConvertViewModel ViewModel { get; }

    private readonly Grid rootGrid = new();
    private readonly CommunityToolkit.WinUI.Controls.TitleBar convertTitleBar = new();
    private readonly ScrollViewer formScrollViewer = new();
    private readonly Grid convertingPanel = new();
    private readonly Grid completionPanel = new();
    private readonly CompositeTransform completionTransform = new();
    private readonly TeachingTip errorTip = new();
    private readonly Button startButton = new();
    private readonly Button cancelButton = new();
    private readonly Button cancelConvertingButton = new();
    private readonly Button finishButton = new();
    private readonly Grid footerSetupGrid = new();

    public ConvertWindow(
        string sourcePath,
        bool isVideo,
        AmmHostServices host)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ViewModel = new ConvertViewModel(sourcePath, isVideo, host);
        ViewModel.ConvertSucceeded += OnConvertSucceeded;
        ViewModel.ConvertFailed += OnConvertFailed;

        Title = ResourceStrings.Get("Convert_Title");
        UiHelpers.ApplyWindowBackdrop(this, host);
        Content = BuildContent();

        convertTitleBar.DisplayMode = CommunityToolkit.WinUI.Controls.DisplayMode.Standard;
        convertTitleBar.Window = this;
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "App", "App.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        var dpi = GetDpiForWindow(handle);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var width = (int)Math.Round(BaseWidth * scale);
        var height = (int)Math.Round(BaseHeight * scale);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = width;
            presenter.PreferredMinimumHeight = height;
        }

        Closed += OnClosed;
    }

    private UIElement BuildContent()
    {
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        convertTitleBar.Title = ResourceStrings.Get("Convert_Title");
        convertTitleBar.FontFamily = UiHelpers.Theme<FontFamily>("ContentControlThemeFontFamily");
        Grid.SetRow(convertTitleBar, 0);

        formScrollViewer.Padding = new Thickness(14, 4, 14, 12);
        formScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        formScrollViewer.Content = BuildForm();
        formScrollViewer.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsSetup)));
        Grid.SetRow(formScrollViewer, 1);

        convertingPanel.Padding = new Thickness(24);
        convertingPanel.Children.Add(BuildConvertingCard());
        Grid.SetRow(convertingPanel, 1);

        completionPanel.Padding = new Thickness(24);
        completionPanel.Opacity = 0;
        completionPanel.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        completionTransform.ScaleX = 0.94;
        completionTransform.ScaleY = 0.94;
        completionTransform.TranslateY = 14;
        completionPanel.RenderTransform = completionTransform;
        completionPanel.Children.Add(BuildCompletionCard());
        Grid.SetRow(completionPanel, 1);

        errorTip.Title = ResourceStrings.Get("Convert_Failed");
        errorTip.PreferredPlacement = TeachingTipPlacementMode.Bottom;

        rootGrid.Children.Add(convertTitleBar);
        rootGrid.Children.Add(formScrollViewer);
        rootGrid.Children.Add(convertingPanel);
        rootGrid.Children.Add(completionPanel);
        rootGrid.Children.Add(BuildFooterBorder());
        rootGrid.Children.Add(errorTip);

        return rootGrid;
    }

    private static Border Card(UIElement child) => new()
    {
        Background = UiHelpers.Theme<Brush>("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = UiHelpers.Theme<Brush>("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(16),
        Child = child
    };

    private static TextBlock Label(string text) => new()
    {
        Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
        Text = text
    };

    private static TextBlock Strong(string text) => new()
    {
        Style = UiHelpers.Theme<Style>("BodyStrongTextBlockStyle"),
        Text = text
    };

    private StackPanel BuildForm()
    {
        var sourceGrid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sourceGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        var sourceName = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var sourceType = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        sourceName.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.SourceName)));
        sourceName.SetBinding(ToolTipService.ToolTipProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.SourcePath)));
        sourceType.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.MediaTypeLabel)));

        var nameLabel = Label(ResourceStrings.Get("Common_File"));
        var typeLabel = Label(ResourceStrings.Get("Common_Type"));
        Grid.SetRow(nameLabel, 0);
        Grid.SetRow(typeLabel, 1);
        Grid.SetRow(sourceName, 0);
        Grid.SetColumn(sourceName, 1);
        Grid.SetRow(sourceType, 1);
        Grid.SetColumn(sourceType, 1);
        sourceGrid.Children.Add(nameLabel);
        sourceGrid.Children.Add(typeLabel);
        sourceGrid.Children.Add(sourceName);
        sourceGrid.Children.Add(sourceType);

        var sourceCard = Card(new StackPanel
        {
            Spacing = 10,
            Children = { Strong(ResourceStrings.Get("Convert_Source")), sourceGrid }
        });

        var profileCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = "Name"
        };
        profileCombo.SetBinding(ComboBox.ItemsSourceProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.Profiles)));
        profileCombo.SetBinding(ComboBox.SelectedItemProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.SelectedProfile), BindingMode.TwoWay));
        profileCombo.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.CanEditOptions)));

        var qualityLabel = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush")
        };
        qualityLabel.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.QualityLabel)));
        var qualityHeader = new Grid { Children = { Label(ResourceStrings.Get("Convert_Quality")), qualityLabel } };

        var quality = new Slider
        {
            Maximum = 100,
            Minimum = 0,
            StepFrequency = 5
        };
        quality.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.IsQualityEnabled)));
        quality.SetBinding(RangeBase.ValueProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.Quality), BindingMode.TwoWay));

        var deinterlace = new CheckBox { Content = ResourceStrings.Get("Convert_Deinterlace") };
        deinterlace.SetBinding(ToggleButton.IsCheckedProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.Deinterlace), BindingMode.TwoWay));
        deinterlace.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.CanEditOptions)));
        deinterlace.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.ShowDeinterlace)));

        var settingsCard = Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Strong(ResourceStrings.Get("Convert_Settings")),
                new StackPanel { Spacing = 6, Children = { Label(ResourceStrings.Get("Convert_Profile")), profileCombo } },
                new StackPanel { Spacing = 4, Children = { qualityHeader, quality } },
                deinterlace
            }
        });

        var destination = new TextBox();
        destination.SetBinding(TextBox.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.DestinationPath), BindingMode.TwoWay));
        destination.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.CanEditOptions)));
        var browse = new Button { Content = ResourceStrings.Get("Common_Browse") };
        browse.Command = ViewModel.BrowseDestinationCommand;
        browse.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.CanEditOptions)));

        var destinationRow = new Grid { ColumnSpacing = 8 };
        destinationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        destinationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        destinationRow.Children.Add(destination);
        Grid.SetColumn(browse, 1);
        destinationRow.Children.Add(browse);

        var suffix = new CheckBox { Content = ResourceStrings.Get("Convert_Append_Suffix") };
        suffix.SetBinding(ToggleButton.IsCheckedProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.AppendConvertedSuffix), BindingMode.TwoWay));
        suffix.SetBinding(Control.IsEnabledProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.CanEditOptions)));

        var destinationCard = Card(new StackPanel
        {
            Spacing = 10,
            Children = { Strong(ResourceStrings.Get("Convert_Destination")), destinationRow, suffix }
        });

        var form = new StackPanel
        {
            Spacing = 10,
            Children = { sourceCard, settingsCard, destinationCard }
        };
        form.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsSetup)));
        return form;
    }

    private Border BuildConvertingCard()
    {
        var ring = new ProgressRing { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center };
        ring.SetBinding(ProgressRing.IsActiveProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.IsConverting)));

        var destinationText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        destinationText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.DestinationPath)));

        var percent = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, Style = UiHelpers.Theme<Style>("BodyStrongTextBlockStyle") };
        percent.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.ProgressPercentageText)));
        var progressHeader = new Grid { Children = { Label(ResourceStrings.Get("Convert_Converting")), percent } };

        var bar = new ProgressBar { Maximum = 100, Minimum = 0 };
        bar.SetBinding(RangeBase.ValueProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.ProgressValue)));

        var eta = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 12,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush")
        };
        eta.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.EstimatedTimeRemainingText)));

        var card = Card(new StackPanel
        {
            Spacing = 14,
            Padding = new Thickness(8, 20, 8, 20),
            Children =
            {
                ring,
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Style = UiHelpers.Theme<Style>("SubtitleTextBlockStyle"),
                    Text = ResourceStrings.Get("Convert_Converting_Ellipsis")
                },
                destinationText,
                new StackPanel
                {
                    Spacing = 6,
                    Margin = new Thickness(0, 4, 0, 0),
                    Children = { progressHeader, bar, eta }
                }
            }
        });
        card.VerticalAlignment = VerticalAlignment.Center;
        convertingPanel.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsConverting)));
        return card;
    }

    private Border BuildCompletionCard()
    {
        var destinationText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
            IsTextSelectionEnabled = true,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        destinationText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(ViewModel, nameof(ViewModel.DestinationPath)));

        var openFile = new Button { MinWidth = 210, HorizontalAlignment = HorizontalAlignment.Center };
        openFile.Command = ViewModel.OpenConvertedFileCommand;
        openFile.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { FontSize = 15, Glyph = "\uE8E5" }, new TextBlock { Text = ResourceStrings.Get("Common_Open_File") } }
        };

        var openLocation = new Button { MinWidth = 210, HorizontalAlignment = HorizontalAlignment.Center };
        openLocation.Command = ViewModel.OpenConvertedLocationCommand;
        openLocation.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { FontSize = 15, Glyph = "\uEC50" }, new TextBlock { Text = ResourceStrings.Get("Common_Open_File_Location") } }
        };

        var card = Card(new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12,
            Padding = new Thickness(8, 20, 8, 20),
            Children =
            {
                new FontIcon
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    FontSize = 44,
                    Foreground = UiHelpers.Theme<Brush>("AccentTextFillColorPrimaryBrush"),
                    Glyph = "\uEC61"
                },
                new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Style = UiHelpers.Theme<Style>("SubtitleTextBlockStyle"),
                    Text = ResourceStrings.Get("Convert_Finished")
                },
                destinationText,
                new StackPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { openFile, openLocation }
                }
            }
        });
        card.VerticalAlignment = VerticalAlignment.Center;
        completionPanel.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsCompleted)));
        return card;
    }

    private Border BuildFooterBorder()
    {
        var footer = BuildFooter();
        var border = new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            BorderBrush = UiHelpers.Theme<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footer
        };
        Grid.SetRow(border, 2);
        return border;
    }

    private Grid BuildFooter()
    {
        var footer = new Grid();

        footerSetupGrid.ColumnSpacing = 12;
        footerSetupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerSetupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        startButton.Content = ResourceStrings.Get("Convert_Start");
        startButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        startButton.Style = UiHelpers.Theme<Style>("AccentButtonStyle");
        startButton.Command = ViewModel.StartCommand;

        cancelButton.Content = ResourceStrings.Get("Common_Cancel");
        cancelButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        cancelButton.Click += OnCancelClick;

        Grid.SetColumn(startButton, 0);
        Grid.SetColumn(cancelButton, 1);
        footerSetupGrid.Children.Add(startButton);
        footerSetupGrid.Children.Add(cancelButton);
        footerSetupGrid.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsSetup)));

        cancelConvertingButton.Content = ResourceStrings.Get("Common_Cancel");
        cancelConvertingButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        cancelConvertingButton.Click += OnCancelClick;
        cancelConvertingButton.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsConverting)));

        finishButton.Content = ResourceStrings.Get("Convert_Finish");
        finishButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        finishButton.Style = UiHelpers.Theme<Style>("AccentButtonStyle");
        finishButton.Click += OnFinishClick;
        finishButton.SetBinding(UIElement.VisibilityProperty, UiHelpers.BindVisibility(ViewModel, nameof(ViewModel.IsCompleted)));

        footer.Children.Add(footerSetupGrid);
        footer.Children.Add(cancelConvertingButton);
        footer.Children.Add(finishButton);
        return footer;
    }

    private void OnConvertSucceeded(object? sender, EventArgs e)
    {
        var storyboard = new Storyboard();
        var duration = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        AddAnimation(storyboard, completionPanel, "Opacity", 0, 1, duration, ease);
        AddAnimation(storyboard, completionTransform, "ScaleX", 0.94, 1.0, duration, ease);
        AddAnimation(storyboard, completionTransform, "ScaleY", 0.94, 1.0, duration, ease);
        AddAnimation(storyboard, completionTransform, "TranslateY", 14, 0, duration, ease);
        storyboard.Begin();
    }

    private static void AddAnimation(
        Storyboard storyboard,
        DependencyObject target,
        string propertyPath,
        double from,
        double to,
        TimeSpan duration,
        EasingFunctionBase easing)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = easing
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, propertyPath);
        storyboard.Children.Add(anim);
    }

    private void OnConvertFailed(object? sender, string error)
    {
        errorTip.Subtitle = error;
        errorTip.Target = rootGrid;
        errorTip.IsOpen = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsConverting)
        {
            ViewModel.CancelOrStop();
            return;
        }
        Close();
    }

    private void OnFinishClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object sender, WindowEventArgs e)
    {
        ViewModel.CancelOrStop();
        ViewModel.ConvertSucceeded -= OnConvertSucceeded;
        ViewModel.ConvertFailed -= OnConvertFailed;
    }
}
