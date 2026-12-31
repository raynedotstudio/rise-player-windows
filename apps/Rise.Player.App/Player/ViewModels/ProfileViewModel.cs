using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>A streaming service, and who is signed in to it once it has said. It may not know a name.</summary>
public sealed partial class ProfileEntry(StreamingProviderAccountViewModel account) : ObservableObject
{
    public StreamingProviderAccountViewModel Account { get; } = account;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Detail), nameof(DetailVisibility), nameof(Picture))]
    public partial StreamingAccountProfile? Profile { get; set; }

    public string Title => Profile?.Name ?? Account.Name;

    public string Detail => Profile switch
    {
        null => string.Empty,
        { Handle: { } handle } => $"{Account.Name} · @{handle.TrimStart('@')}",
        _ => Account.Name,
    };

    public Visibility DetailVisibility => (Detail.Length > 0).ToVisibility();

    public ImageSource? Picture => PictureAddress is { } picture
        ? new BitmapImage(picture) { DecodePixelWidth = 40, DecodePixelType = DecodePixelType.Logical }
        : null;

    internal Uri? PictureAddress => Uri.TryCreate(Profile?.AvatarUrl, UriKind.Absolute, out var picture) ? picture : null;
}

/// <summary>Who the listener is on each streaming service, for the bottom of the sidebar.</summary>
public sealed partial class ProfileViewModel
{
    private readonly IUiDispatcher dispatcher;

    /// <summary>Raised when who is signed in is known, or has changed.</summary>
    internal event Action? Changed;

    internal ProfileViewModel(IStreamingAuthService authService, IUiDispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        Accounts = new StreamingServicesSettingsViewModel(authService, dispatcher);
        Entries = [.. Accounts.Providers.Select(account => new ProfileEntry(account))];
        StreamingSessionStore.SessionChanged += OnSessionChanged;
        foreach (var entry in Entries) _ = LoadAsync(entry);
    }

    public StreamingServicesSettingsViewModel Accounts { get; }

    public IReadOnlyList<ProfileEntry> Entries { get; }

    /// <summary>The one to show where there is only room for one: of the service the listener wants first, if it knows them.</summary>
    internal ProfileEntry? Shown
    {
        get
        {
            var first = StreamingSessionStore.First;
            return Entries.Where(entry => entry.Profile is not null).OrderByDescending(entry => entry.Account.Provider == first).FirstOrDefault();
        }
    }

    internal void Close()
    {
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        Accounts.Unsubscribe();
    }

    private void OnSessionChanged(object? sender, StreamingProvider provider) => dispatcher.Enqueue(() =>
    {
        if (Entries.FirstOrDefault(entry => entry.Account.Provider == provider) is not { } entry) return;
        entry.Profile = null;
        Changed?.Invoke();
        _ = LoadAsync(entry);
    });

    private async Task LoadAsync(ProfileEntry entry)
    {
        if (!entry.Account.IsSignedIn) return;
        try
        {
            var profile = await StreamingShell.Client.AccountAsync(entry.Account.Provider);
            // They may have signed out while the service was asked.
            if (profile is null || !entry.Account.IsSignedIn) return;
            entry.Profile = profile;
            Changed?.Invoke();
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"Could not read who is signed in: {ex.Message}"); }
    }
}
