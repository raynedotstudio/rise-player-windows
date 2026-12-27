using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using System;

namespace Rise.Amm;

public sealed class SongFilePage : Page
{
	private readonly TextBlock fileName = new() { VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis };
	private readonly TextBlock fileType = new() { VerticalAlignment = VerticalAlignment.Center };
	private readonly HyperlinkButton convertLink = new() { Content = ResourceStrings.Get("Menu_Convert") };
	private readonly TextBlock opensWith = new() { TextTrimming = TextTrimming.CharacterEllipsis };
	private readonly Button opensWithButton = new();
	private readonly MenuFlyoutItem changeOpensWithItem = new();
	private readonly HyperlinkButton locationLink = new();
	private readonly TextBlock locationText = new() { TextWrapping = TextWrapping.Wrap };
	private readonly TextBlock sizeText = new() { VerticalAlignment = VerticalAlignment.Center };
	private readonly TextBlock createdText = new();
	private readonly TextBlock modifiedText = new();
	private readonly Button createdButton = new();
	private readonly Button modifiedButton = new();
	private readonly Flyout createdFlyout = new() { Placement = FlyoutPlacementMode.Bottom };
	private readonly Flyout modifiedFlyout = new() { Placement = FlyoutPlacementMode.Bottom };
	private readonly Button openLocationButton = new();
	private readonly Button windowsPropertiesButton = new();
	private readonly DatePicker createdDatePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
	private readonly TimePicker createdTimePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
	private readonly DatePicker modifiedDatePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
	private readonly TimePicker modifiedTimePicker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

	public SongPropertiesViewModel ViewModel { get; private set; } = null!;

	public SongFilePage(SongPropertiesViewModel vm)
	{
		Content = BuildContent();
		ViewModel = vm;
		Bind();
	}

	private void Bind()
	{
		var vm = ViewModel;
		fileName.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Filename)));
		fileType.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Extension)));
		opensWith.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.OpensWith)));
		opensWithButton.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));
		locationLink.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));
		locationLink.Command = vm.OpenFileLocationCommand;
		locationText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Location)));
		sizeText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Size)));
		createdText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Created)));
		modifiedText.SetBinding(TextBlock.TextProperty, UiHelpers.Bind(vm, nameof(vm.Modified)));
		createdButton.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));
		modifiedButton.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));
		convertLink.Command = vm.ConvertCommand;
		convertLink.Visibility = vm is { IsVideo: true, IsLocal: true } ? Visibility.Visible : Visibility.Collapsed;
		changeOpensWithItem.Command = vm.ChangeOpensWithCommand;
		openLocationButton.Command = vm.OpenFileLocationCommand;
		openLocationButton.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));
		windowsPropertiesButton.Command = vm.OpenWindowsPropertiesCommand;
		windowsPropertiesButton.SetBinding(IsEnabledProperty, UiHelpers.Bind(vm, nameof(vm.IsLocal)));

		createdDatePicker.SetBinding(DatePicker.DateProperty, UiHelpers.Bind(vm, nameof(vm.PendingCreatedDate), BindingMode.TwoWay));
		createdTimePicker.SetBinding(TimePicker.TimeProperty, UiHelpers.Bind(vm, nameof(vm.PendingCreatedTime), BindingMode.TwoWay));
		modifiedDatePicker.SetBinding(DatePicker.DateProperty, UiHelpers.Bind(vm, nameof(vm.PendingModifiedDate), BindingMode.TwoWay));
		modifiedTimePicker.SetBinding(TimePicker.TimeProperty, UiHelpers.Bind(vm, nameof(vm.PendingModifiedTime), BindingMode.TwoWay));
	}

	private UIElement BuildContent()
	{
		var card = UiHelpers.Card(new StackPanel
		{
			Spacing = 14,
			Children =
			{
				BuildTopGrid(),
				UiHelpers.CardDivider(),
				BuildLocationGrid(),
				UiHelpers.CardDivider(),
				BuildDatesGrid()
			}
		});

		var actions = new StackPanel
		{
			Spacing = 8,
			Children =
			{
				FullWidthButton(openLocationButton, '\uEC50', ResourceStrings.Get("Common_Open_File_Location"), 16),
				FullWidthButton(windowsPropertiesButton, null, ResourceStrings.Get("File_Windows_Properties"), 14, pathIcon: true)
			}
		};

		return new StackPanel
		{
			Spacing = 8,
			Children = { card, actions }
		};
	}

	private Grid BuildTopGrid()
	{
		var grid = LabelValueGrid(30, 30, 30);
		AddLabel(grid, ResourceStrings.Get("File_Name"), 0, 0);
		AddLabel(grid, ResourceStrings.Get("Common_File_Type"), 1, 0);
		AddLabel(grid, ResourceStrings.Get("File_Opens_With"), 2, 0);
		Place(grid, fileName, 0, 1);
		convertLink.Style = UiHelpers.InlineLinkButtonStyle();
		Place(grid, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { fileType, convertLink } }, 1, 1);

		opensWithButton.Style = UiHelpers.InlineFlyoutButtonStyle();
		opensWithButton.Content = opensWith;
		var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
		changeOpensWithItem.Icon = new FontIcon { Glyph = "\uE70F" };
		changeOpensWithItem.Text = ResourceStrings.Get("File_Change");
		menu.Items.Add(changeOpensWithItem);
		opensWithButton.Flyout = menu;
		Place(grid, opensWithButton, 2, 1);
		return grid;
	}

	private Grid BuildLocationGrid()
	{
		var grid = LabelValueGrid(null, 30);
		AddLabel(grid, ResourceStrings.Get("Common_Location"), 0, 0);
		AddLabel(grid, ResourceStrings.Get("Common_Size"), 1, 0);
		locationLink.Style = UiHelpers.InlineLinkButtonStyle();
		locationLink.Content = locationText;
		Place(grid, locationLink, 0, 1);
		Place(grid, sizeText, 1, 1);
		return grid;
	}

	private Grid BuildDatesGrid()
	{
		var grid = LabelValueGrid(30, 30);
		AddLabel(grid, ResourceStrings.Get("File_Created"), 0, 0);
		AddLabel(grid, ResourceStrings.Get("File_Modified"), 1, 0);

		createdFlyout.Content = BuildDateFlyoutContent(
			ResourceStrings.Get("File_Date_Created"), ResourceStrings.Get("File_Time_Created"), createdDatePicker, createdTimePicker,
			OnApplyCreatedDateClick, OnCancelCreatedDateClick);
		createdButton.Style = UiHelpers.InlineFlyoutButtonStyle();
		createdButton.Content = createdText;
		createdButton.Flyout = createdFlyout;
		Place(grid, createdButton, 0, 1);

		modifiedFlyout.Content = BuildDateFlyoutContent(
			ResourceStrings.Get("File_Date_Modified"), ResourceStrings.Get("File_Time_Modified"), modifiedDatePicker, modifiedTimePicker,
			OnApplyModifiedDateClick, OnCancelModifiedDateClick);
		modifiedButton.Style = UiHelpers.InlineFlyoutButtonStyle();
		modifiedButton.Content = modifiedText;
		modifiedButton.Flyout = modifiedFlyout;
		Place(grid, modifiedButton, 1, 1);
		return grid;
	}

	private static StackPanel BuildDateFlyoutContent(
		string dateLabel, string timeLabel,
		DatePicker datePicker, TimePicker timePicker,
		RoutedEventHandler onApply, RoutedEventHandler onCancel)
	{
		var applyButton = new Button
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Content = ResourceStrings.Get("Common_Apply"),
			Style = UiHelpers.Theme<Style>("AccentButtonStyle")
		};
		applyButton.Click += onApply;
		var cancelButton = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Content = ResourceStrings.Get("Common_Cancel") };
		cancelButton.Click += onCancel;

		var buttons = new Grid { ColumnSpacing = 8 };
		buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		Grid.SetColumn(applyButton, 0);
		Grid.SetColumn(cancelButton, 1);
		buttons.Children.Add(applyButton);
		buttons.Children.Add(cancelButton);

		return new StackPanel
		{
			Width = 290,
			Spacing = 12,
			Children =
			{
				FlyoutRow(0xE787, dateLabel, datePicker),
				FlyoutRow(0xE823, timeLabel, timePicker),
				buttons
			}
		};
	}

	private static StackPanel FlyoutRow(int glyph, string label, FrameworkElement picker)
	{
		var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		header.Children.Add(new FontIcon { FontSize = 14, Glyph = char.ConvertFromUtf32(glyph) });
		header.Children.Add(new TextBlock { Style = UiHelpers.Theme<Style>("BodyStrongTextBlockStyle"), Text = label });
		return new StackPanel { Spacing = 6, Children = { header, picker } };
	}

	private void OnApplyCreatedDateClick(object sender, RoutedEventArgs e)
	{
		ViewModel.ApplyCreatedDateCommand.Execute(null);
		createdFlyout.Hide();
	}

	private void OnCancelCreatedDateClick(object sender, RoutedEventArgs e) => createdFlyout.Hide();

	private void OnApplyModifiedDateClick(object sender, RoutedEventArgs e)
	{
		ViewModel.ApplyModifiedDateCommand.Execute(null);
		modifiedFlyout.Hide();
	}

	private void OnCancelModifiedDateClick(object sender, RoutedEventArgs e) => modifiedFlyout.Hide();

	private static Button FullWidthButton(Button button, char? glyph, string text, int iconSize, bool pathIcon = false)
	{
		button.HorizontalAlignment = HorizontalAlignment.Stretch;
		var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		if (pathIcon)
		{
			row.Children.Add(new PathIcon
			{
				Width = 14,
				Height = 14,
				Data = FourSquaresGeometry()
			});
		}
		else if (glyph is char g)
		{
			row.Children.Add(new FontIcon { FontSize = iconSize, Glyph = g.ToString() });
		}
		row.Children.Add(new TextBlock { Text = text });
		button.Content = row;
		return button;
	}

	private static Geometry FourSquaresGeometry()
	{
		var geometry = new PathGeometry();
		foreach (var (x, y) in new[] { (0.0, 0.0), (7.5, 0.0), (0.0, 7.5), (7.5, 7.5) })
		{
			var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(x, y), IsClosed = true };
			figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x + 6.5, y) });
			figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x + 6.5, y + 6.5) });
			figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x, y + 6.5) });
			geometry.Figures.Add(figure);
		}
		return geometry;
	}

	// Two-column label/value grid; each row is a fixed height, or Auto when null.
	private static Grid LabelValueGrid(params double?[] rowHeights)
	{
		var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		foreach (var h in rowHeights)
		{
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = h is double d ? new GridLength(d) : GridLength.Auto
			});
		}
		return grid;
	}

	private static void AddLabel(Grid grid, string text, int row, int column)
	{
		var tb = new TextBlock
		{
			VerticalAlignment = VerticalAlignment.Center,
			Foreground = UiHelpers.Theme<Brush>("TextFillColorSecondaryBrush"),
			Text = text
		};
		Place(grid, tb, row, column);
	}

	private static void Place(Grid grid, FrameworkElement element, int row, int column)
	{
		Grid.SetRow(element, row);
		Grid.SetColumn(element, column);
		grid.Children.Add(element);
	}
}
