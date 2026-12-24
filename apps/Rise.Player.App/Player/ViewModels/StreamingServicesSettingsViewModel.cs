using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>
/// Manages sign-in state for music streaming providers shown in library settings.
/// </summary>
public sealed partial class StreamingServicesSettingsViewModel : ObservableObject
{
    private readonly IUiDispatcher dispatcher;
    private bool subscribed;

    internal StreamingServicesSettingsViewModel(IStreamingAuthService authService, IUiDispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        Providers = new[]
        {
            new StreamingProviderAccountViewModel(StreamingProvider.AppleMusic, authService, SetError),
            new StreamingProviderAccountViewModel(StreamingProvider.Spotify, authService, SetError),
        };
        Subscribe();
    }

    public IReadOnlyList<StreamingProviderAccountViewModel> Providers { get; }

    public StreamingProviderAccountViewModel AppleMusic => Providers.First(account => account.Provider == StreamingProvider.AppleMusic);

    public StreamingProviderAccountViewModel Spotify => Providers.First(account => account.Provider == StreamingProvider.Spotify);

    /// <summary>Which service is signed in to, shown without opening the list of them.</summary>
    [ObservableProperty]
    public partial string AccountDescription { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string? ErrorMessage { get; set; }

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The fused library setting's description: what it does, or while it is on, how its library is coming along.</summary>
    [ObservableProperty]
    public partial string FusedLibraryDescription { get; set; } = string.Empty;

    public void Subscribe()
    {
        if (subscribed) return;
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        StreamingLibraryStore.StatusChanged += OnLibraryStatusChanged;
        subscribed = true;
        Refresh();
    }

    public void Unsubscribe()
    {
        if (!subscribed) return;
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        StreamingLibraryStore.StatusChanged -= OnLibraryStatusChanged;
        subscribed = false;
    }

    public void Refresh()
    {
        foreach (var provider in Providers)
            provider.Refresh();
        AccountDescription = Providers.FirstOrDefault(provider => provider.IsSignedIn) is { } active
            ? Strings.Format("Settings_StreamingAccounts_SignedIn", active.Name)
            : Strings.Get("Settings_StreamingAccounts_SignedOut");
        FusedLibraryDescription = DescribeFusedLibrary(StreamingLibraryStore.Status);
    }

    private void OnLibraryStatusChanged(object? sender, EventArgs e) =>
        FusedLibraryDescription = DescribeFusedLibrary(StreamingLibraryStore.Status);

    private static string DescribeFusedLibrary(StreamingLibraryStatus status) => status switch
    {
        { IsReading: true, Provider: not null } => status.ReadingText(),
        { Provider: { } provider, ReadFailed: true } =>
            Strings.Format("Settings_FusedLibrary_Failed.Text", StreamingProviderNames.Of(provider)),
        { Provider: { } provider } =>
            Strings.Format("Settings_FusedLibrary_Ready.Text", status.SongCount.ToString("N0"), StreamingProviderNames.Of(provider)),
        _ => Strings.Get("Settings_FusedLibrary.Description"),
    };

    private void SetError(string? message) => ErrorMessage = message;

    // Signing in or out of one service changes whether the other can be signed in to, so every card refreshes.
    private void OnSessionChanged(object? sender, StreamingProvider provider) => dispatcher.Enqueue(Refresh);
}

/// <summary>
/// View model for a single music streaming provider settings card.
/// </summary>
public sealed partial class StreamingProviderAccountViewModel : ObservableObject
{
    private readonly IStreamingAuthService authService;
    private readonly Action<string?> setError;

    internal StreamingProviderAccountViewModel(
        StreamingProvider provider,
        IStreamingAuthService authService,
        Action<string?> setError)
    {
        Provider = provider;
        Name = StreamingProviderNames.Of(provider);
        this.authService = authService;
        this.setError = setError;
        Refresh();
    }

    public StreamingProvider Provider { get; }
    public string Name { get; }
    public string Logo => StreamingLogos.For(Provider);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDescription))]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleAuth))]
    public partial bool IsBusy { get; set; }

    /// <summary>The other service the user is signed in to, which has to be signed out of before this one can be used.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDescription))]
    [NotifyPropertyChangedFor(nameof(CanToggleAuth))]
    public partial string? BlockedBy { get; set; }

    public string StatusDescription =>
        IsSignedIn ? "Signed in"
        : BlockedBy is { } other ? $"Sign out of {other} to use {Name}. Rise Player uses one streaming service at a time."
        : "Not signed in";

    public string ActionButtonText => IsSignedIn ? "Sign out" : "Sign in";
    public bool CanToggleAuth => !IsBusy && (IsSignedIn || BlockedBy is null);

    public void Refresh()
    {
        IsSignedIn = authService.GetSession(Provider) is not null;
        BlockedBy = !IsSignedIn && StreamingSessionStore.SignedInProvider is { } active && active != Provider
            ? StreamingProviderNames.Of(active)
            : null;
    }

    [RelayCommand]
    private async Task ToggleAuthAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        setError(null);
        try
        {
            if (IsSignedIn)
                await authService.SignOutAsync(Provider);
            else
                await authService.SignInAsync(Provider);
            Refresh();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            setError($"Failed to update {Name} sign-in: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
