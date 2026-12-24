using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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

        Profiles = isVideo
            ? new ConvertProfile[]
            {
                new(ResourceStrings.Get("Convert_Profile_Video_H264_Aac_Mp4"), ".mp4", "mp4", "libx264", "aac", true, false),
                new(ResourceStrings.Get("Convert_Profile_Video_H264_Mp3_Mp4"), ".mp4", "mp4", "libx264", "libmp3lame", true, false),
                new(ResourceStrings.Get("Convert_Profile_Video_Vp9_Opus_Webm"), ".webm", "webm", "libvpx-vp9", "libopus", true, false),
                new(ResourceStrings.Get("Convert_Profile_Video_H264_Aac_Mkv"), ".mkv", "matroska", "libx264", "aac", true, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Mp3"), ".mp3", "mp3", "", "libmp3lame", false, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Flac"), ".flac", "flac", "", "flac", false, true)
            }
            : new ConvertProfile[]
            {
                new(ResourceStrings.Get("Convert_Profile_Audio_Mp3"), ".mp3", "mp3", "", "libmp3lame", false, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Aac_M4a"), ".m4a", "mp4", "", "aac", false, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Flac"), ".flac", "flac", "", "flac", false, true),
                new(ResourceStrings.Get("Convert_Profile_Audio_Ogg_Vorbis"), ".ogg", "ogg", "", "libvorbis", false, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Opus"), ".opus", "opus", "", "libopus", false, false),
                new(ResourceStrings.Get("Convert_Profile_Audio_Wav_Pcm"), ".wav", "wav", "", "pcm_s16le", false, true)
            };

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
            if (convertStopwatch == null || ProgressValue < 2.0 || convertStopwatch.Elapsed.TotalSeconds < 1.0)
                return ResourceStrings.Get("Convert_Estimating_Time_Remaining");
            var remainingSeconds = convertStopwatch.Elapsed.TotalSeconds * (100.0 - ProgressValue) / ProgressValue;
            if (remainingSeconds < 1.0) return ResourceStrings.Get("Convert_Almost_Done");
            var eta = TimeSpan.FromSeconds(Math.Ceiling(remainingSeconds));
            var formatted = eta.TotalHours >= 1 ? eta.ToString(@"h\:mm\:ss") : eta.ToString(@"m\:ss");
            return ResourceStrings.Format("Convert_Estimated_Time_Remaining", formatted);
        }
    }

    public string QualityLabel
    {
        get
        {
            if (SelectedProfile.IsLossless) return ResourceStrings.Get("Convert_Quality_Lossless");
            var tierKey = Quality switch
            {
                >= 85 => "Convert_Quality_Very_High",
                >= 65 => "Convert_Quality_High",
                >= 40 => "Convert_Quality_Medium",
                _ => "Convert_Quality_Compact"
            };
            return ResourceStrings.Format("Convert_Quality_Percent_Tier", Quality, ResourceStrings.Get(tierKey));
        }
    }

    partial void OnSelectedProfileChanged(ConvertProfile value) => UpdateDestinationForProfile();
    partial void OnAppendConvertedSuffixChanged(bool value) => UpdateDestinationForProfile();
    partial void OnDestinationPathChanged(string value) => OnPropertyChanged(nameof(CanStart));

    private void UpdateDestinationForProfile()
    {
        var dir = Path.GetDirectoryName(SourcePath) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(SourcePath);
        var suffix = AppendConvertedSuffix ? "-converted" : "";
        var candidate = Path.Combine(dir, $"{baseName}{suffix}{SelectedProfile.Extension}");
        if (string.Equals(candidate, SourcePath, StringComparison.OrdinalIgnoreCase))
            candidate = Path.Combine(dir, $"{baseName}-converted{SelectedProfile.Extension}");
        DestinationPath = candidate;
    }

    // The player's pickers and shell calls can fail. Without FlowExceptionsToTaskScheduler the command
    // rethrows on the UI thread and closes the player.
    [RelayCommand(FlowExceptionsToTaskScheduler = true)]
    private async Task BrowseDestinationAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(DestinationPath);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = Path.GetFileNameWithoutExtension(SourcePath) + "-converted";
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
