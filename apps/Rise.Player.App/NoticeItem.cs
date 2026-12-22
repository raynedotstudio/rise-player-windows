using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player;
using Rise.App.Player.Services;

namespace Rise.App;

public enum NoticeAction
{
    None,
    OpenExtensions,
    Restart,
    Resume,
}

public sealed class NoticeItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public NoticeItem(string title, string body, string glyph, Brush? titleBrush, NoticeAction action = NoticeAction.None, bool isError = false, bool showTitle = true, ImageSource? image = null, bool isWorking = false)
    {
        Title = title;
        this.body = body;
        IsWorking = isWorking;
        Glyph = glyph;
        Image = image;
        TitleBrush = titleBrush;
        Action = action;
        IsError = isError;
        ShowTitle = showTitle ? Visibility.Visible : Visibility.Collapsed;
    }

    public string Title { get; }

    private string body;
    public string Body
    {
        get => body;
        set
        {
            if (body == value) return;
            body = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Body)));
        }
    }

    /// <summary>
    /// The notice is about something still going on: it has a spinner for an icon, its bar shows how far that has come,
    /// and it stays until it is done.
    /// </summary>
    public bool IsWorking { get; }
    public Visibility ShowSpinner => IsWorking.ToVisibility();

    // How much there is to do is not known at first.
    private bool isIndeterminate;
    public bool IsIndeterminate
    {
        get => isIndeterminate;
        set
        {
            if (isIndeterminate == value) return;
            isIndeterminate = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsIndeterminate)));
        }
    }

    public string Glyph { get; }
    public ImageSource? Image { get; }
    public Visibility ShowImage => Image is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ShowGlyph => (Image is null && !IsWorking).ToVisibility();
    private Brush? titleBrush;
    public Brush? TitleBrush
    {
        get => titleBrush;
        set
        {
            if (ReferenceEquals(titleBrush, value)) return;
            titleBrush = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBrush)));
        }
    }
    public NoticeAction Action { get; }
    public bool IsError { get; }

    // Only errors carry a copy button; the heading is hidden for generic notices.
    public Visibility ShowCopy => IsError ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowTitle { get; }

    public Visibility ShowAction => Action == NoticeAction.None ? Visibility.Collapsed : Visibility.Visible;

    public string ActionText => Action switch
    {
        NoticeAction.OpenExtensions => Strings.Get("Settings_Extensions.Header"),
        NoticeAction.Restart => Strings.Get("Settings_Language_RestartButton.Content"),
        NoticeAction.Resume => Strings.Get("Ui_Resume_Button.Text"),
        _ => string.Empty,
    };

    // Copied text for the copy button: the title followed by the body.
    public string CopyText => $"{Title}{System.Environment.NewLine}{Body}";

    // Fill of the bar, 0 to 100: the time until the notice closes by itself, or how far the work it is about has come.
    private double progress;
    public double Progress
    {
        get => progress;
        set
        {
            if (progress == value) return;
            progress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
        }
    }

    public bool IsPaused { get; set; }
    public bool IsDismissing { get; set; }

    private Visibility showProgress = Visibility.Collapsed;
    public Visibility ShowProgress
    {
        get => showProgress;
        set
        {
            if (showProgress == value) return;
            showProgress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowProgress)));
        }
    }
}
