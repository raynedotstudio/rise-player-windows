using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>How far a streaming sign-in has got. Only <see cref="Page"/> shows the service's own web page.</summary>
internal enum StreamingSignInStage
{
    Connecting,
    // The user has to type something into the service's page.
    Page,
    // Signed in on the page; the session, or the account's plan, is still being read.
    Checking,
    // The page was already signed in from before.
    AlreadySignedIn,
    NeedsPremium,
    Failed
}

/// <summary>
/// What the streaming sign-in dialog shows: the provider, the stage the sign-in is at and what can be done there.
/// The dialog itself drives the embedded browser and captures the session.
/// </summary>
public sealed partial class StreamingSignInViewModel : ObservableObject
{
    private readonly string name;

    internal StreamingSignInViewModel(StreamingProvider provider)
    {
        Provider = provider;
        name = StreamingProviderNames.Of(provider);
    }

    internal StreamingProvider Provider { get; }

    // Signing in to Spotify goes on to set up its player, so the name alone says it better.
    public string Title => Provider == StreamingProvider.Spotify ? name : Strings.Format("StreamingSignIn_Title", name);

    internal StreamingSignInStage Stage { get; private set; }

    // The page is loading while it is in view. Unseen, the status says so instead.
    [ObservableProperty] public partial bool IsPageLoading { get; private set; }

    public bool ShowsStatus => Stage != StreamingSignInStage.Page;

    public bool IsWorking => Stage is StreamingSignInStage.Connecting or StreamingSignInStage.Checking;

    public bool HasActions => ShowsStatus && !IsWorking;

    public bool CanUseOtherAccount => Stage == StreamingSignInStage.AlreadySignedIn;

    public string StatusGlyph => Stage switch
    {
        StreamingSignInStage.AlreadySignedIn => "\uE77B",
        StreamingSignInStage.NeedsPremium => "\uE946",
        _ => "\uE783",
    };

    public string StatusTitle => Stage switch
    {
        StreamingSignInStage.Connecting => Strings.Format("StreamingSignIn_Connecting", name),
        StreamingSignInStage.Checking => Strings.Get("StreamingSignIn_Checking"),
        StreamingSignInStage.AlreadySignedIn => Strings.Format("StreamingSignIn_Already", name),
        StreamingSignInStage.NeedsPremium => Strings.Get("StreamingSignIn_NeedsPremium"),
        StreamingSignInStage.Failed => Strings.Format("StreamingSignIn_Failed", name),
        _ => "",
    };

    public string StatusText { get; private set; } = "";

    public bool HasStatusText => StatusText.Length > 0;

    public string PrimaryText => Strings.Get(Stage switch
    {
        StreamingSignInStage.AlreadySignedIn => "StreamingSignIn_Continue",
        StreamingSignInStage.NeedsPremium => "StreamingSignIn_OtherAccount.Content",
        _ => "StreamingSignIn_Retry",
    });

    internal void Show(StreamingSignInStage stage, string text = "")
    {
        if (stage == Stage && text == StatusText) return;
        Stage = stage;
        StatusText = text;
        IsPageLoading = false;
        // Everything shown follows from these two.
        OnPropertyChanged(string.Empty);
    }

    internal void ShowPageLoading(bool isLoading) => IsPageLoading = isLoading && Stage == StreamingSignInStage.Page;
}
