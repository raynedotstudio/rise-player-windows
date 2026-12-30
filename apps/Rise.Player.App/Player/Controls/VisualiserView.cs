using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Extensions;
using Rise.Library.Native;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>Something that lies over the visualiser and has it blurred behind, as much as its strength from 0 to 1.</summary>
internal sealed record VisualiserPanel(double X, double Y, double Width, double Height, double Radius, double Strength);

/// <summary>
/// The visualiser. The shared library hears what the app plays and draws it on a surface of its own, which this shows, so
/// it looks the same whichever player the sound comes from.
/// </summary>
public sealed partial class VisualiserView : SwapChainPanel, IDisposable
{
    // It takes a moment to make and some memory to keep, so it stays for a while once it is hidden. Music is often paused
    // for as long.
    private static readonly TimeSpan KeptHidden = TimeSpan.FromSeconds(60);

    private readonly OnScreenWatcher onScreen;
    private readonly DispatcherQueueTimer release;
    private RiseVisualiser? visualiser;
    private IReadOnlyList<VisualiserPanel> panels = [];
    private bool isOpening;
    private bool isDisposed;

    public static readonly DependencyProperty EffectProperty = DependencyProperty.Register(
        nameof(Effect), typeof(AudioVisualisation), typeof(VisualiserView),
        new PropertyMetadata(AudioVisualisation.AlbumArt, (sender, _) => ((VisualiserView)sender).Update()));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(VisualiserView),
        new PropertyMetadata(false, (sender, _) => ((VisualiserView)sender).Update()));

    public static readonly DependencyProperty SongProperty = DependencyProperty.Register(
        nameof(Song), typeof(string), typeof(VisualiserView),
        new PropertyMetadata("", (sender, _) => ((VisualiserView)sender).Tell()));

    /// <summary>What to draw. The album cover is nothing to draw here.</summary>
    public AudioVisualisation Effect
    {
        get => (AudioVisualisation)GetValue(EffectProperty);
        set => SetValue(EffectProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    /// <summary>Which song plays. Some visualisers change with it.</summary>
    public string Song
    {
        get => (string)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    /// <summary>How many frames have been shown.</summary>
    internal long Frames => visualiser?.Frames ?? 0;

    public VisualiserView()
    {
        release = DispatcherQueue.CreateTimer();
        release.Interval = KeptHidden;
        release.IsRepeating = false;
        release.Tick += (_, _) => Close();
        onScreen = new OnScreenWatcher(this, Update);
        SizeChanged += (_, _) => Resize();
        CompositionScaleChanged += (_, _) => Resize();
        VisualiserLook.Changed += OnLookChanged;
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
    }

    private bool IsShown => onScreen.IsOnScreen && IsDrawn && !isDisposed;

    // The others are pictures and videos, which another view shows.
    private bool IsDrawn => Effect is not (AudioVisualisation.AlbumArt or AudioVisualisation.ArtistImages or AudioVisualisation.SpotifyCanvas);

    private void Update()
    {
        if (IsShown)
        {
            release.Stop();
            if (visualiser is null) Open();
        }
        else if (visualiser is not null && !release.IsRunning)
        {
            release.Start();
        }
        Tell();
    }

    private async void Open()
    {
        if (isOpening) return;
        isOpening = true;
        RiseVisualiser? opened = null;
        try
        {
            opened = await Task.Run(() =>
            {
                var made = new RiseVisualiser();
                made.Change(VisualiserLook.All());
                return made;
            });
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Append("visualiser.log", $"The visualiser could not start: {ex.Message}");
        }
        finally
        {
            isOpening = false;
        }
        if (opened is null) return;
        if (!IsShown)
        {
            opened.Dispose();
            return;
        }
        visualiser = opened;
        // It may have changed while this was opening.
        opened.Change(VisualiserLook.All());
        Resize();
        Tell();
        Show(opened.Surface);
    }

    private void Tell()
    {
        if (visualiser is null) return;
        var state = new JsonObject
        {
            ["song"] = Song,
            ["isPlaying"] = IsPlaying,
            ["isShown"] = IsShown,
            ["panels"] = PanelsJson(),
        };
        // What it drew last stays while it fades out.
        if (IsDrawn)
        {
            state["effect"] = Effect.ToString();
            state["tweaks"] = VisualiserTweaks.Of(Effect == AudioVisualisation.Custom ? VisualiserLook.PresetId : Effect.ToString());
        }
        visualiser.Change(state.ToJsonString());
    }

    /// <summary>Says what lies over it. This may be called for every frame.</summary>
    internal void ShowPanels(IReadOnlyList<VisualiserPanel> shown)
    {
        if (panels.SequenceEqual(shown)) return;
        panels = shown;
        visualiser?.Change(new JsonObject { ["panels"] = PanelsJson() }.ToJsonString());
    }

    private JsonArray PanelsJson() => new([.. panels.Select(panel => new JsonObject
    {
        ["x"] = panel.X,
        ["y"] = panel.Y,
        ["width"] = panel.Width,
        ["height"] = panel.Height,
        ["radius"] = panel.Radius,
        ["strength"] = panel.Strength,
    })]);

    private void Resize()
    {
        if (ActualWidth > 0 && ActualHeight > 0 && CompositionScaleX > 0) visualiser?.Resize(ActualWidth, ActualHeight, CompositionScaleX);
    }

    private void OnSettingChanged(string key)
    {
        if (key == SettingKey.PlayerVisualiserTweaks) DispatcherQueue.TryEnqueue(Tell);
    }

    private void OnLookChanged(string changes)
    {
        visualiser?.Change(changes);
        // Another preset may have been changed in other ways.
        DispatcherQueue.TryEnqueue(Tell);
    }

    private void Close()
    {
        if (visualiser is not { } closed) return;
        visualiser = null;
        Show(0);
        // Waits for the frame it is drawing.
        _ = Task.Run(closed.Dispose);
    }

    private void Show(nint surface)
    {
        try { Marshal.ThrowExceptionForHR(WinRT.CastExtensions.As<ISwapChainPanelNative>(this).SetSwapChain(surface)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        VisualiserLook.Changed -= OnLookChanged;
        PlayerSettingsStore.Instance.Changed -= OnSettingChanged;
        release.Stop();
        onScreen.Dispose();
        Close();
        GC.SuppressFinalize(this);
    }
}
