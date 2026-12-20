using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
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

    public NoticeItem(string title, string body, string glyph, Brush? titleBrush, NoticeAction action = NoticeAction.None, bool isError = false, bool showTitle = true, ImageSource? image = null)
    {
        Title = title;
        Body = body;
        Glyph = glyph;
        Image = image;
        TitleBrush = titleBrush;
        Action = action;
        IsError = isError;
        ShowTitle = showTitle ? Visibility.Visible : Visibility.Collapsed;
    }

    public string Title { get; }
    public string Body { get; }
    public string Glyph { get; }
    public ImageSource? Image { get; }
    public Visibility ShowImage => Image is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ShowGlyph => Image is null ? Visibility.Visible : Visibility.Collapsed;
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

    // Fill of the auto-dismiss bar, 0 to 100. The bar is full when the notice closes.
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
