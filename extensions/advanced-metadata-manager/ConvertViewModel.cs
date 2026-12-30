using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.Amm;

public sealed partial class ConvertViewModel : ObservableObject
{
    private readonly AmmHostServices host;
    private CancellationTokenSource? convertCts;
    private Stopwatch? convertStopwatch;

    public event EventHandler? ConvertSucceeded;
    public event EventHandler<string>? ConvertFailed;

    public ConvertViewModel(
        string sourcePath,
        bool isVideo,
        AmmHostServices host)
    {
        this.host = host;
        SourcePath = sourcePath;
        SourceName = Path.GetFileName(sourcePath);
        IsVideo = isVideo;

        Profiles = host.Tags.Core.Choices(isVideo).Select(choice => new ConvertProfile(
            ResourceStrings.Get("Convert_Profile_" + choice.Name), choice.Extension, choice.ContainerFormat,
            choice.VideoCodec, choice.AudioCodec, choice.IsVideoOutput, choice.IsLossless)).ToArray();

        SelectedProfile = Profiles[0];
        UpdateDestinationForProfile();
    }

    public string SourcePath { get; }
    public string SourceName { get; }
    public bool IsVideo { get; }
    public string MediaTypeLabel => ResourceStrings.Get(IsVideo ? "Convert_Media_Type_Video_File" : "Convert_Media_Type_Audio_File");
    public IReadOnlyList<ConvertProfile> Profiles { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDeinterlace))]
    [NotifyPropertyChangedFor(nameof(IsQualityEnabled))]
    [NotifyPropertyChangedFor(nameof(QualityLabel))]
    public partial ConvertProfile SelectedProfile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityLabel))]
    public partial int Quality { get; set; } = 75;

    [ObservableProperty] public partial bool Deinterlace { get; set; }
    [ObservableProperty] public partial bool AppendConvertedSuffix { get; set; } = true;
    [ObservableProperty] public partial string DestinationPath { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanEditOptions))]
    [NotifyPropertyChangedFor(nameof(IsSetup))]
    public partial bool IsConverting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetup))]
    [NotifyPropertyChangedFor(nameof(IsNotCompleted))]
    public partial bool IsCompleted { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentageText))]
    [NotifyPropertyChangedFor(nameof(EstimatedTimeRemainingText))]
    public partial double ProgressValue { get; set; }

    public bool IsSetup => !IsConverting && !IsCompleted;
    public bool IsNotCompleted => !IsCompleted;
    public bool ShowDeinterlace => IsVideo && SelectedProfile.IsVideoOutput;
    public bool IsQualityEnabled => !SelectedProfile.IsLossless && !IsConverting;
    public bool CanEditOptions => !IsConverting;
    public bool CanStart => !IsConverting && !string.IsNullOrWhiteSpace(DestinationPath);

    public string ProgressPercentageText => $"{Math.Round(ProgressValue):0}%";

    public string EstimatedTimeRemainingText
    {
        get
        {
            if (convertStopwatch == null || host.Tags.Core.SecondsLeft(convertStopwatch.Elapsed, ProgressValue) is not { } seconds)
                return ResourceStrings.Get("Convert_Estimating_Time_Remaining");
            if (seconds == 0) return ResourceStrings.Get("Convert_Almost_Done");
            var eta = TimeSpan.FromSeconds(seconds);
            var formatted = eta.TotalHours >= 1 ? eta.ToString(@"h\:mm\:ss") : eta.ToString(@"m\:ss");
            return ResourceStrings.Format("Convert_Estimated_Time_Remaining", formatted);
        }
    }

    public string QualityLabel
    {
        get
        {
            if (SelectedProfile.IsLossless) return ResourceStrings.Get("Convert_Quality_Lossless");
            var tier = ResourceStrings.Get("Convert_Quality_" + host.Tags.Core.QualityName(Quality));
            return ResourceStrings.Format("Convert_Quality_Percent_Tier", Quality, tier);
        }
    }

    partial void OnSelectedProfileChanged(ConvertProfile value) => UpdateDestinationForProfile();
    partial void OnAppendConvertedSuffixChanged(bool value) => UpdateDestinationForProfile();
    partial void OnDestinationPathChanged(string value) => OnPropertyChanged(nameof(CanStart));

    private void UpdateDestinationForProfile() =>
        DestinationPath = host.Tags.Core.Destination(SourcePath, SelectedProfile.Extension, AppendConvertedSuffix);

    // The player's pickers and shell calls can fail. Without FlowExceptionsToTaskScheduler the command
    // rethrows on the UI thread and closes the player.
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task BrowseDestinationAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(DestinationPath);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = Path.GetFileNameWithoutExtension(host.Tags.Core.Destination(SourcePath, SelectedProfile.Extension, withSuffix: true));
        var picked = await host.PickSaveDestinationAsync(baseName, SelectedProfile.Extension, SelectedProfile.Name);
        if (!string.IsNullOrWhiteSpace(picked))
            DestinationPath = picked;
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsConverting || string.IsNullOrWhiteSpace(DestinationPath)) return;
        IsConverting = true;
        ProgressValue = 0;
        convertStopwatch = Stopwatch.StartNew();
        convertCts = new CancellationTokenSource();
        void OnProgress(double p) => ProgressValue = Math.Clamp(p, 0, 100);

        try
        {
            var request = new MediaConvertRequest(
                SourcePath,
                DestinationPath,
                SelectedProfile,
                Quality,
                ShowDeinterlace && Deinterlace);
            await host.ConvertAsync(request, OnProgress, convertCts.Token);
            await host.Tags.CopyMetadataAsync(SourcePath, DestinationPath);
            ProgressValue = 100;
            IsCompleted = true;
            ConvertSucceeded?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            // The player removes its unfinished file. One that was already at the destination is not this command's to delete.
        }
        catch (Exception ex)
        {
            ConvertFailed?.Invoke(this, ex.Message);
        }
        finally
        {
            convertStopwatch?.Stop();
            convertStopwatch = null;
            convertCts.Dispose();
            convertCts = null;
            IsConverting = false;
        }
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task OpenConvertedFileAsync()
    {
        if (File.Exists(DestinationPath))
            await host.OpenFileAsync(DestinationPath);
    }

    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task OpenConvertedLocationAsync()
    {
        if (File.Exists(DestinationPath))
            await host.OpenFileLocationAsync(DestinationPath);
    }

    public void CancelOrStop() => convertCts?.Cancel();
}
