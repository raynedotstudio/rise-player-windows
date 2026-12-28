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

    private static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "Parts", typeof(object), typeof(ListViewExtensions), new PropertyMetadata(null));

    // What was found inside a row and set on it. Rows are used again and again while scrolling, and looking through one
    // each time leaves so much for .NET to tidy up that the list stops for it.
    private sealed class RowParts(SelectorItem container)
    {
        private Border? border;
        private ListViewItemPresenter? presenter;

        // Not there until the row has its template.
        internal Border? Border => border ??= VisualTreeHelpers.FindDescendant<Border>(container);
        internal ListViewItemPresenter? Presenter => presenter ??= VisualTreeHelpers.FindDescendant<ListViewItemPresenter>(container);
        internal Thickness? Margin { get; set; }
        internal CornerRadius? CornerRadius { get; set; }
    }

    private static RowParts PartsOf(SelectorItem container)
    {
        if (container.GetValue(PartsProperty) is RowParts known) return known;
        var parts = new RowParts(container);
        container.SetValue(PartsProperty, parts);
        return parts;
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
        if (PartsOf(container).Border is not { } border) return;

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
        var parts = PartsOf(args.ItemContainer);
        if (GetItemCornerRadius(sender) is not { } cornerRadius || parts.CornerRadius == cornerRadius || parts.Presenter is not { } presenter) return;
        presenter.CornerRadius = cornerRadius;
        parts.CornerRadius = cornerRadius;
    }

    private static void ItemMarginOnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Phase > 0 || args.InRecycleQueue || GetItemMargin(sender) is not { } margin) return;
        // Set before the row is first measured, as the row's own part of the look comes too late to make it shorter.
        if (Look.Current.RowHeight is { } height) args.ItemContainer.MinHeight = height;
        // Windows 11 ListViewItem has an inner Border with a 4,2,4,2 margin; set that instead of the container margin.
        var parts = PartsOf(args.ItemContainer);
        if (parts.Margin == margin || parts.Border is not { } border) return;
        border.Margin = margin;
        parts.Margin = margin;
    }

    }
