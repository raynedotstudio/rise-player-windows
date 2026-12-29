using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>A device in the audio flyout.</summary>
public sealed partial class AudioDeviceItem(string id, string name, string glyph) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Glyph { get; } = glyph;

    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string Status { get; set; } = "";

    public bool HasStatus => Status.Length > 0;

    /// <summary>What it picks: Spotify's device, or null for one that Windows casts to.</summary>
    internal SpotifyDevice? Spotify { get; init; }

    internal bool Shows(AudioDeviceItem other) => (Id, Name, Glyph) == (other.Id, other.Name, other.Glyph);
}

/// <summary>What the audio flyout shows: the volume, and the devices that what is open can play on.</summary>
public sealed partial class AudioPanel : UserControl
{
    private const string Here = "";

    private readonly ObservableCollection<AudioDeviceItem> devices = [];
    private PlayerViewModel? model;
    private CastingDevices? casting;
    private string? connectingTo;
    private bool isSyncing;

    public AudioPanel()
    {
        InitializeComponent();
        DeviceList.ItemsSource = devices;
        AutomationProperties.SetName(VolumeSlider, Strings.Get("Audio_Volume"));
    }

    /// <param name="device">Null is this computer.</param>
    internal static string GlyphOf(SpotifyDevice? device) => device is null or { IsHere: true } ? "\uE977" : device.Kind switch
    {
        "smartphone" => "\uE8EA",
        "tablet" => "\uE70A",
        "computer" => "\uE977",
        "tv" or "cast_video" or "stb" => "\uE7F4",
        "game_console" => "\uE7FC",
        "automobile" => "\uE804",
        _ => "\uE7F5",
    };

    /// <summary>Looks for devices from here on, until <see cref="Stop"/>.</summary>
    internal void Start(PlayerViewModel shown)
    {
        Stop();
        model = shown;
        model.PropertyChanged += OnModelChanged;
        StreamingShell.Client.SpotifyDevicesChanged += OnSpotifyDevicesChanged;
        ShowVolume();
        ShowDevices();
    }

    internal void Stop()
    {
        if (model is null) return;
        model.PropertyChanged -= OnModelChanged;
        StreamingShell.Client.SpotifyDevicesChanged -= OnSpotifyDevicesChanged;
        casting?.Dispose();
        casting = null;
        connectingTo = null;
        model = null;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Volume) or nameof(PlayerViewModel.MuteGlyph) or nameof(PlayerViewModel.MaxVolume)
            or nameof(PlayerViewModel.PlayingOn) or nameof(PlayerViewModel.CanChangeVolume)) ShowVolume();
        // Another song can be one that plays on other devices.
        if (e.PropertyName is nameof(PlayerViewModel.IsOnSpotify) or nameof(PlayerViewModel.Properties)) ShowDevices();
    }

    private void OnSpotifyDevicesChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ShowDevices);

    private void ShowVolume()
    {
        if (model is null) return;
        isSyncing = true;
        VolumeSlider.Maximum = model.MaxVolume;
        VolumeSlider.Value = model.Volume;
        isSyncing = false;
        var canChange = model.CanChangeVolume;
        VolumeSlider.IsEnabled = MuteButton.IsEnabled = canChange;
        VolumeRow.Visibility = (canChange || model.OtherDevice is null).ToVisibility();
        VolumeValue.Text = model.Volume.ToString();
        MuteIcon.Glyph = model.MuteGlyph;
        AutomationProperties.SetName(MuteButton, model.MuteText);
        ToolTipService.SetToolTip(MuteButton, model.MuteText);
        VolumeNote.Visibility = (!canChange && model.OtherDevice is not null).ToVisibility();
        if (!canChange && model.OtherDevice is { } device) VolumeNote.Text = Strings.Format("Audio_VolumeThere", device);
    }

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!isSyncing && model is not null) model.Volume = (int)Math.Round(e.NewValue);
    }

    private void OnMuteClick(object sender, RoutedEventArgs e) => model?.ToggleMuteCommand.Execute(null);

    private void ShowDevices()
    {
        if (model is null) return;
        if (model.IsOnSpotify) ShowSpotifyDevices();
        else ShowCastingDevices();
    }

    private void ShowSpotifyDevices()
    {
        casting?.Dispose();
        casting = null;
        var items = StreamingShell.Client.SpotifyDevices
            // This computer stays at the top, wherever Spotify has it.
            .OrderByDescending(device => device.IsHere)
            .Select(device => new AudioDeviceItem(device.Id, device.Name, GlyphOf(device)) { Spotify = device, IsActive = device.IsActive })
            .ToList();
        if (items.Find(item => item.IsActive)?.Id == connectingTo) connectingTo = null;
        var hasOthers = items.Exists(item => item.Spotify is { IsHere: false });
        if (items.Count == 0) items.Add(ThisDevice(isActive: true));
        Show(items, "Audio_Playing", isLooking: false, hasOthers ? null : Strings.Get("Devices_None.Text"));
    }

    private void ShowCastingDevices()
    {
        var path = model!.Properties?.Path;
        if (!CastingDevices.CanCast(path))
        {
            casting?.Dispose();
            casting = null;
            DevicesArea.Visibility = Visibility.Collapsed;
            return;
        }
        casting ??= new CastingDevices(DispatcherQueue, ShowDevices);
        var items = casting.Found.Select(device => new AudioDeviceItem(device.Id, device.Name, Icons.Cast) { IsActive = device.Id == CastingDevices.ActiveId }).ToList();
        items.Insert(0, ThisDevice(isActive: CastingDevices.ActiveId is null));
        var note = casting.IsUnavailable ? "Cast_Discovery_Unavailable.Text" : !casting.IsLooking && items.Count == 1 ? "Cast_No_Devices.Text" : null;
        Show(items, "Audio_Connected", casting.IsLooking, note is null ? null : Strings.Get(note));
    }

    private AudioDeviceItem ThisDevice(bool isActive) => new(Here, Strings.Get("Audio_ThisDevice"), GlyphOf(null)) { IsActive = isActive };

    // Rows that are already there stay, so the list does not flicker as devices come and go.
    private void Show(List<AudioDeviceItem> items, string activeStatus, bool isLooking, string? note)
    {
        DevicesArea.Visibility = Visibility.Visible;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (i >= devices.Count) devices.Add(item);
            else if (!devices[i].Shows(item) || devices[i].Spotify?.Id != item.Spotify?.Id) devices[i] = item;
            var row = devices[i];
            row.IsConnecting = item.Id == connectingTo;
            row.IsActive = item.IsActive;
            row.Status = row.IsConnecting ? Strings.Get("Audio_Connecting") : item.IsActive ? Strings.Get(activeStatus) : "";
        }
        while (devices.Count > items.Count) devices.RemoveAt(devices.Count - 1);
        LookingRing.IsActive = isLooking;
        DevicesNote.Text = note ?? "";
        DevicesNote.Visibility = (note is not null).ToVisibility();
    }

    private void OnDeviceClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AudioDeviceItem { IsActive: false } item || model is not { } shown || connectingTo == item.Id) return;
        shown.Run(() => SwitchToAsync(item, shown));
    }

    private async Task SwitchToAsync(AudioDeviceItem item, PlayerViewModel shown)
    {
        connectingTo = item.Id;
        ShowDevices();
        try
        {
            if (item.Spotify is { } device) await shown.PlaySpotifyOnAsync(device);
            else if (item.Id == Here) await CastingDevices.DisconnectAsync();
            else if (shown.Properties?.Path is { } path) await CastingDevices.CastAsync(item.Id, item.Name, path);
        }
        finally
        {
            // Another one may have been picked meanwhile.
            if (connectingTo == item.Id) connectingTo = null;
            ShowDevices();
        }
    }
}
