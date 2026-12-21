using CommunityToolkit.Mvvm.ComponentModel;

namespace Rise.App.Player.ViewModels;

/// <summary>
/// What the streaming sign-in dialog shows: the provider, whether the sign-in page is loading, and any error.
/// The dialog itself drives the embedded browser and captures the session.
/// </summary>
public sealed partial class StreamingSignInViewModel : ObservableObject
{
    internal StreamingSignInViewModel(StreamingProvider provider)
    {
        Provider = provider;
        ProviderName = provider == StreamingProvider.AppleMusic ? "Apple Music" : "Spotify";
    }

    internal StreamingProvider Provider { get; }

    public string ProviderName { get; }

    public string Title => $"Sign in to {ProviderName}";

    public string Instructions => Provider == StreamingProvider.AppleMusic
        ? "Sign in with your Apple Account. With an Apple Music subscription, songs play in full in Rise Media Player. This window closes on its own once you're signed in."
        : "Sign in with your Spotify Premium account. Songs play in full in Rise Media Player. This window closes on its own once you're signed in.";

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; set; } = "";

    public bool HasError => ErrorMessage.Length > 0;
}
