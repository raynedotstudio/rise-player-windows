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

    /// <summary>Which services are signed in to and how their libraries are coming along, shown without opening the list of them.</summary>
    [ObservableProperty]
    public partial string AccountDescription { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial string? ErrorMessage { get; set; }

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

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
        Describe();
    }

    private void OnLibraryStatusChanged(object? sender, EventArgs e) =>
        Describe();

    // Of a library that is being read, or else of all of them.
    private void Describe()
    {
        var signedIn = Providers.Where(provider => provider.IsSignedIn).Select(provider => provider.Name).ToArray();
        AccountDescription = StreamingLibraryStore.Status is { IsReading: true, Provider: not null } reading ? reading.ReadingText()
            : signedIn.Length == 0 ? Strings.Get("Settings_StreamingAccounts_SignedOut")
            : Strings.Format("Settings_StreamingAccounts_SignedIn", string.Join(", ", signedIn));
        foreach (var provider in Providers) provider.Describe();
    }

    private void SetError(string? message) => ErrorMessage = message;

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
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleAuth))]
    public partial bool IsBusy { get; set; }

    /// <summary>Whether the service is signed in to, and how many songs of its library are here.</summary>
    [ObservableProperty]
    public partial string StatusDescription { get; private set; } = string.Empty;

    public string ActionButtonText => Strings.Get(IsSignedIn ? "Settings_StreamingAccount_SignOut" : "Settings_StreamingAccount_SignIn");
    public bool CanToggleAuth => !IsBusy;

    public void Refresh()
    {
        IsSignedIn = authService.GetSession(Provider) is not null;
        Describe();
    }

    internal void Describe() => StatusDescription = !IsSignedIn ? Strings.Get("Settings_StreamingAccount_SignedOut")
        : StreamingShell.Client.LibraryStatuses.FirstOrDefault(status => status.Provider == Provider) switch
        {
            { IsReading: true } status => status.ReadingText(),
            { ReadFailed: true } => Strings.Get("Settings_StreamingLibrary_Failed"),
            { SongCount: > 0 } status => Strings.Format("Settings_StreamingLibrary_Ready", status.SongCount.ToString("N0")),
            _ => Strings.Get("Settings_StreamingAccount_SignedIn"),
        };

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
