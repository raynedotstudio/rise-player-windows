using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.App.Player.ViewModels;

// Drives the first-run flow. The settings step hosts the real settings pages, so every preference can be changed there.
internal sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly PlayerViewModel player;
    private readonly PlayerSettingsStore settings = PlayerSettingsStore.Instance;
    private bool finished;
    private int installedExtensions;

    public OnboardingViewModel(PlayerViewModel player)
    {
        this.player = player;
        installedExtensions = ExtensionStore.Packages.Installed().Count;
        LibraryFolders.CollectionChanged += OnLibraryFoldersChanged;
    }

    // Library folders shown in the summary.
    public ObservableCollection<LibraryFolderItem> LibraryFolders => player.LibraryFolders;

    public static IReadOnlyList<OnboardingStep> Steps { get; } = new[]
    {
        OnboardingStep.Welcome,
        OnboardingStep.Settings,
        OnboardingStep.Done,
    };

    [ObservableProperty]
    public partial int StepIndex { get; set; }

    public OnboardingStep CurrentStep => Steps[StepIndex];

    public bool CanGoBack => StepIndex > 0;

    public bool IsLastStep => StepIndex == Steps.Count - 1;

    // Shown from the first step so the bar reads as a started setup rather than an empty one.
    private const double InitialProgress = 5;

    // Progress as a 0-100 value for the progress bar.
    public double Progress => Steps.Count <= 1 ? 100 : InitialProgress + StepIndex * (100.0 - InitialProgress) / (Steps.Count - 1);

    public string StepCounterText => Strings.Format("Onboarding_StepCounter.Text", StepIndex + 1, Steps.Count);

    public string NextLabel => CurrentStep == OnboardingStep.Welcome
        ? Strings.Get("Onboarding_GetStarted.Content")
        : Strings.Get("Onboarding_Next.Content");

    public string LibraryFolderSummary => LibraryFolders.Count switch
    {
        0 => Strings.Get("Onboarding_AddMedia_Empty.Text"),
        1 => Strings.Format("Onboarding_AddMedia_FolderCount_One.Text", LibraryFolders.Count),
        _ => Strings.Format("Onboarding_AddMedia_FolderCount_Many.Text", LibraryFolders.Count),
    };

    public string DoneSummaryText => installedExtensions switch
    {
        0 => Strings.Get("Onboarding_Extensions_None_Installed.Text"),
        1 => Strings.Format("Onboarding_Extensions_Installed_One.Text", 1),
        _ => Strings.Format("Onboarding_Extensions_Installed_Many.Text", installedExtensions),
    };

    public Visibility EmptyLibraryVisibility => LibraryFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility WelcomeVisibility => VisibilityFor(OnboardingStep.Welcome);
    public Visibility SettingsVisibility => VisibilityFor(OnboardingStep.Settings);
    public Visibility DoneVisibility => VisibilityFor(OnboardingStep.Done);
    public Visibility NoLibraryFoldersVisibility => EmptyLibraryVisibility;
    public Visibility BackVisibility => CanGoBack ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SkipVisibility => IsLastStep ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NextVisibility => IsLastStep ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FinishVisibility => IsLastStep ? Visibility.Visible : Visibility.Collapsed;

    partial void OnStepIndexChanged(int value)
    {
        if (CurrentStep == OnboardingStep.Done) installedExtensions = ExtensionStore.Packages.Installed().Count;
        OnPropertyChanged(nameof(CurrentStep));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(IsLastStep));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(StepCounterText));
        OnPropertyChanged(nameof(NextLabel));
        OnPropertyChanged(nameof(DoneSummaryText));
        OnPropertyChanged(nameof(WelcomeVisibility));
        OnPropertyChanged(nameof(SettingsVisibility));
        OnPropertyChanged(nameof(DoneVisibility));
        OnPropertyChanged(nameof(BackVisibility));
        OnPropertyChanged(nameof(SkipVisibility));
        OnPropertyChanged(nameof(NextVisibility));
        OnPropertyChanged(nameof(FinishVisibility));
    }

    private void OnLibraryFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(LibraryFolderSummary));
        OnPropertyChanged(nameof(EmptyLibraryVisibility));
        OnPropertyChanged(nameof(NoLibraryFoldersVisibility));
    }

    private Visibility VisibilityFor(OnboardingStep step) => CurrentStep == step ? Visibility.Visible : Visibility.Collapsed;

    [RelayCommand]
    private void Next()
    {
        if (StepIndex < Steps.Count - 1) StepIndex++;
    }

    [RelayCommand]
    private void Back()
    {
        if (StepIndex > 0) StepIndex--;
    }

    // Raised once when onboarding ends, from Finish or Skip.
    public event EventHandler? Finished;

    // Marks onboarding as seen. Settings pages already persisted every change as the user made it.
    [RelayCommand]
    private void Finish()
    {
        if (finished) return;
        finished = true;
        settings.SaveHasSeenWelcome();
        player.ApplyCrossfadeSettings();
        Finished?.Invoke(this, EventArgs.Empty);
    }
}

internal enum OnboardingStep
{
    Welcome,
    Settings,
    Done,
}
