using Microsoft.UI.Xaml;

namespace Rise.App.Player;

public sealed partial class ContentUnavailableView
{
    /// <summary>
    /// Identifies the <see cref="IsOpen"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen),
        typeof(bool),
        typeof(ContentUnavailableView),
        new PropertyMetadata(false, OnPropertyChanged));

    /// <summary>
    /// Gets or sets a value that indicates whether the <see cref="ContentUnavailableView"/>
    /// is open.
    /// </summary>
    public bool IsOpen
    {
        get { return (bool)GetValue(IsOpenProperty); }
        set { SetValue(IsOpenProperty, value); }
    }

    /// <summary>
    /// Identifies the <see cref="ContentOpacity"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty ContentOpacityProperty = DependencyProperty.Register(
        nameof(ContentOpacity),
        typeof(double),
        typeof(ContentUnavailableView),
        new PropertyMetadata(0.6));

    /// <summary>
    /// Gets or sets how strongly the picture shows. It is faded by default, which suits an icon but not a logo.
    /// </summary>
    public double ContentOpacity
    {
        get { return (double)GetValue(ContentOpacityProperty); }
        set { SetValue(ContentOpacityProperty, value); }
    }

    /// <summary>
    /// Identifies the <see cref="Offset"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        nameof(Offset),
        typeof(Thickness),
        typeof(ContentUnavailableView),
        new PropertyMetadata(new Thickness(0, -108, 0, 0)));

    /// <summary>
    /// Gets or sets the margin that places the view. The default lifts it to the middle of a whole page, over the
    /// space its title leaves; inside a page's content that would put it over what comes before it.
    /// </summary>
    public Thickness Offset
    {
        get { return (Thickness)GetValue(OffsetProperty); }
        set { SetValue(OffsetProperty, value); }
    }

    /// <summary>
    /// Identifies the <see cref="Title"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(ContentUnavailableView),
        new PropertyMetadata(default(string), OnPropertyChanged));

    /// <summary>
    /// Gets or sets the title of the <see cref="ContentUnavailableView"/>.
    /// </summary>
    public string? Title
    {
        get { return (string?)GetValue(TitleProperty); }
        set { SetValue(TitleProperty, value); }
    }

    /// <summary>
    /// Identifies the <see cref="Message"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(ContentUnavailableView),
        new PropertyMetadata(default(string), OnPropertyChanged));

    /// <summary>
    /// Gets or sets the message of the <see cref="ContentUnavailableView"/>.
    /// </summary>
    public string? Message
    {
        get { return (string?)GetValue(MessageProperty); }
        set { SetValue(MessageProperty, value); }
    }

    /// <summary>
    /// Identifies the <see cref="ActionContent"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty ActionContentProperty = DependencyProperty.Register(
        nameof(ActionContent),
        typeof(object),
        typeof(ContentUnavailableView),
        new PropertyMetadata(null, OnPropertyChanged));

    /// <summary>
    /// Gets or sets the action content of the <see cref="ContentUnavailableView"/>.
    /// </summary>
    public object ActionContent
    {
        get { return GetValue(ActionContentProperty); }
        set { SetValue(ActionContentProperty, value); }
    }

    private static void OnPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (ContentUnavailableView)sender;
        control.OnPropertyChanged(args);
    }
}
