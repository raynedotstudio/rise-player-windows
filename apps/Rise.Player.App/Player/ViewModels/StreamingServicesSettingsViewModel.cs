using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Rise.App.Player.ViewModels;

/// <summary>
/// Manages sign-in state for music streaming providers shown in library settings.
/// </summary>
public sealed partial class StreamingServicesSettingsViewModel : ObservableObject
{
    private readonly DispatcherQueue dispatcher;
    private bool subscribed;

    internal StreamingServicesSettingsViewModel(IStreamingAuthService authService, DispatcherQueue dispatcher)
    {
        this.dispatcher = dispatcher;
        Providers = new[]
        {
            new StreamingProviderAccountViewModel(
                StreamingProvider.AppleMusic,
                "Apple Music",
                "\uE8D6",
                authService,
                SetError),
            new StreamingProviderAccountViewModel(
                StreamingProvider.Spotify,
                "Spotify",
                "\uEC4F",
                authService,
                SetError),
        };
        Subscribe();
    }

    public IReadOnlyList<StreamingProviderAccountViewModel> Providers { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string? ErrorMessage { get; set; }

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

    public void Subscribe()
    {
        if (subscribed) return;
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        subscribed = true;
        Refresh();
    }

    public void Unsubscribe()
    {
        if (!subscribed) return;
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        subscribed = false;
    }

    public void Refresh()
    {
        foreach (var provider in Providers)
            provider.Refresh();
    }

    private void SetError(string? message) => ErrorMessage = message;

    private void OnSessionChanged(object? sender, StreamingProvider provider)
    {
        dispatcher.TryEnqueue(() =>
        {
            foreach (var item in Providers)
            {
                if (item.Provider == provider)
                    item.Refresh();
            }
        });
    }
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
        string name,
        string iconGlyph,
        IStreamingAuthService authService,
        Action<string?> setError)
    {
        Provider = provider;
        Name = name;
        IconGlyph = iconGlyph;
        this.authService = authService;
        this.setError = setError;
        Refresh();
    }

    public StreamingProvider Provider { get; }
    public string Name { get; }
    public string IconGlyph { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDescription))]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleAuth))]
    public partial bool IsBusy { get; set; }

    public string StatusDescription => IsSignedIn ? "Signed in" : "Not signed in";
    public string ActionButtonText => IsSignedIn ? "Sign out" : "Sign in";
    public bool CanToggleAuth => !IsBusy;

    public void Refresh() => IsSignedIn = authService.GetSession(Provider) is not null;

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
