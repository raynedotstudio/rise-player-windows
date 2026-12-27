using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Attached properties for ListViewBase items, ported from Screenbox's Extensions\ListViewExtensions.cs.
public static class ListViewExtensions
{
    public static readonly DependencyProperty ItemCornerRadiusProperty = DependencyProperty.RegisterAttached(
        "ItemCornerRadius",
        typeof(CornerRadius?),
        typeof(ListViewExtensions),
        new PropertyMetadata(null, OnItemCornerRadiusPropertyChanged));

    public static CornerRadius? GetItemCornerRadius(ListViewBase element) =>
        (CornerRadius?)element.GetValue(ItemCornerRadiusProperty);

    public static void SetItemCornerRadius(ListViewBase element, CornerRadius? value) =>
        element.SetValue(ItemCornerRadiusProperty, value);

    public static readonly DependencyProperty ItemMarginProperty = DependencyProperty.RegisterAttached(
        "ItemMargin",
        typeof(Thickness?),
        typeof(ListViewExtensions),
        new PropertyMetadata(null, OnItemMarginPropertyChanged));

    public static Thickness? GetItemMargin(ListViewBase element) =>
        (Thickness?)element.GetValue(ItemMarginProperty);

    public static void SetItemMargin(ListViewBase element, Thickness? value) =>
        element.SetValue(ItemMarginProperty, value);

    public static readonly DependencyProperty AlternateBackgroundProperty = DependencyProperty.RegisterAttached(
        "AlternateBackground",
        typeof(Brush),
        typeof(ListViewExtensions),
        new PropertyMetadata(null, OnAlternatingPropertyChanged));

    public static Brush? GetAlternateBackground(ListViewBase element) =>
        (Brush?)element.GetValue(AlternateBackgroundProperty);

    public static void SetAlternateBackground(ListViewBase element, Brush? value) =>
        element.SetValue(AlternateBackgroundProperty, value);

    public static readonly DependencyProperty AlternateBorderBrushProperty = DependencyProperty.RegisterAttached(
        "AlternateBorderBrush",
        typeof(Brush),
        typeof(ListViewExtensions),
        new PropertyMetadata(null, OnAlternatingPropertyChanged));

    public static Brush? GetAlternateBorderBrush(ListViewBase element) =>
        (Brush?)element.GetValue(AlternateBorderBrushProperty);

    public static void SetAlternateBorderBrush(ListViewBase element, Brush? value) =>
        element.SetValue(AlternateBorderBrushProperty, value);

    public static readonly DependencyProperty AlternateBorderThicknessProperty = DependencyProperty.RegisterAttached(
        "AlternateBorderThickness",
        typeof(Thickness),
        typeof(ListViewExtensions),
        new PropertyMetadata(default(Thickness), OnAlternatingPropertyChanged));

    public static Thickness GetAlternateBorderThickness(ListViewBase element) =>
        (Thickness)element.GetValue(AlternateBorderThicknessProperty);

    public static void SetAlternateBorderThickness(ListViewBase element, Thickness value) =>
        element.SetValue(AlternateBorderThicknessProperty, value);

    private static void OnListViewBaseUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListViewBase listViewBase)
        {
            listViewBase.ContainerContentChanging -= ItemCornerRadiusOnContainerContentChanging;
            listViewBase.ContainerContentChanging -= ItemMarginOnContainerContentChanging;
            listViewBase.ContainerContentChanging -= AlternatingOnContainerContentChanging;
            listViewBase.ActualThemeChanged -= AlternatingOnActualThemeChanged;
            listViewBase.Unloaded -= OnListViewBaseUnloaded;
        }
    }

    private static void OnItemCornerRadiusPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is ListViewBase listViewBase)
        {
            listViewBase.ContainerContentChanging -= ItemCornerRadiusOnContainerContentChanging;
            listViewBase.Unloaded -= OnListViewBaseUnloaded;

            if (GetItemCornerRadius(listViewBase) != null)
            {
                listViewBase.ContainerContentChanging += ItemCornerRadiusOnContainerContentChanging;
                listViewBase.Unloaded += OnListViewBaseUnloaded;
            }
        }
    }

    private static void OnItemMarginPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is ListViewBase listViewBase)
        {
            listViewBase.ContainerContentChanging -= ItemMarginOnContainerContentChanging;
            listViewBase.Unloaded -= OnListViewBaseUnloaded;

            if (GetItemMargin(listViewBase) != null)
            {
                listViewBase.ContainerContentChanging += ItemMarginOnContainerContentChanging;
                listViewBase.Unloaded += OnListViewBaseUnloaded;
            }
        }
    }

    private static void OnAlternatingPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is ListViewBase listViewBase)
        {
            listViewBase.ContainerContentChanging -= AlternatingOnContainerContentChanging;
            listViewBase.ActualThemeChanged -= AlternatingOnActualThemeChanged;
            listViewBase.Unloaded -= OnListViewBaseUnloaded;

            if (GetAlternateBackground(listViewBase) != null)
            {
                listViewBase.ContainerContentChanging += AlternatingOnContainerContentChanging;
                listViewBase.ActualThemeChanged += AlternatingOnActualThemeChanged;
                listViewBase.Unloaded += OnListViewBaseUnloaded;
                listViewBase.Loaded -= AlternatingOnLoaded;
                listViewBase.Loaded += AlternatingOnLoaded;
                ApplyAlternatingToRealizedRows(listViewBase);
            }
        }
    }

    // Theme changes don't regenerate rows, so the alternating brushes are re-applied to the rows already on screen.
    private static void AlternatingOnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (sender is ListViewBase listViewBase) ApplyAlternatingToRealizedRows(listViewBase);
    }

    // A page is kept while another is shown, and the rows may have been told to look different by then.
    private static void AlternatingOnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ListViewBase listViewBase) return;
        listViewBase.ContainerContentChanging -= AlternatingOnContainerContentChanging;
        listViewBase.ContainerContentChanging += AlternatingOnContainerContentChanging;
        ApplyAlternatingToRealizedRows(listViewBase);
    }

    // Also for a list whose rows were moved: those between keep the look of their old places.
    internal static void ApplyAlternatingToRealizedRows(ListViewBase listViewBase)
    {
        if (GetAlternateBackground(listViewBase) is not { } evenBackground) return;
        // The theme-bound brush is re-read from the current theme so the new values apply to rows already on screen.
        var index = 0;
        foreach (var item in listViewBase.Items)
        {
            if (listViewBase.ContainerFromIndex(index) is SelectorItem container)
            {
                ApplyAlternating(listViewBase, container, index % 2 == 0, evenBackground);
            }
            index++;
        }
    }

    // Even rows get the card background and a border on their inner Border; odd rows are cleared.
    private static void AlternatingOnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Phase > 0 || args.InRecycleQueue || GetAlternateBackground(sender) is not { } evenBackground) return;
        ApplyAlternating(sender, args.ItemContainer, args.ItemIndex % 2 == 0, evenBackground);
    }

    private static void ApplyAlternating(ListViewBase sender, SelectorItem container, bool isEven, Brush evenBackground)
    {
        isEven &= Look.Current.ShadeRows;
        container.Background = isEven ? evenBackground : null;
        var border = VisualTreeHelpers.FindDescendant<Border>(container);
        if (border == null) return;

        if (isEven)
        {
            border.Background = evenBackground;
            border.BorderBrush = GetAlternateBorderBrush(sender);
            border.BorderThickness = GetAlternateBorderThickness(sender);
        }
        else
        {
            border.Background = null;
            border.BorderThickness = default;
        }
    }

    private static void ItemCornerRadiusOnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Phase > 0 || args.InRecycleQueue) return;
        var presenter = VisualTreeHelpers.FindDescendant<ListViewItemPresenter>(args.ItemContainer);
        if (presenter != null && GetItemCornerRadius(sender) is { } cornerRadius)
        {
            presenter.CornerRadius = cornerRadius;
        }
    }

    private static void ItemMarginOnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Phase > 0 || args.InRecycleQueue || GetItemMargin(sender) is not { } margin) return;
        // Set before the row is first measured, as the row's own part of the look comes too late to make it shorter.
        if (Look.Current.RowHeight is { } height) args.ItemContainer.MinHeight = height;
        // Windows 11 ListViewItem has an inner Border with a 4,2,4,2 margin; set that instead of the container margin.
        var border = VisualTreeHelpers.FindDescendant<Border>(args.ItemContainer);
        if (border != null)
        {
            border.Margin = margin;
        }
    }

    }
