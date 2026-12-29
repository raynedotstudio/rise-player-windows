using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Windows.System;
using Rise.Library.Native;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// One composition path supplies both menu surfaces; only presentation differs.
internal sealed class PlayerMenus : IDisposable
{
    private readonly PlayerViewModel model;
    private readonly List<Action> updates = new();
    private readonly List<FlyoutBase> flyouts = new();
    private TransportControl visibleControls;
    private readonly List<MenuFlyoutItemBase> overflowGroup = new();
    private readonly List<MenuFlyoutItemBase> extensionItems = new();
    internal IReadOnlyList<FlyoutBase> Flyouts => flyouts;
    internal MenuFlyout Options { get; } = new();
    internal MenuFlyout Context { get; } = new();
    internal MenuFlyout Aspect { get; } = new();
    internal MenuFlyout Tracks { get; } = new();
    internal MenuFlyout Speed { get; } = new();
    internal MenuFlyout Quality { get; } = new();
    // It can be taller than a compact overlay, so it may reach over the edges of the window.
    internal Flyout Subtitles { get; } = new() { ShouldConstrainToRootBounds = false };

    private readonly IntPtr owner;
    private readonly Action showVideoPanel;
    private readonly Action showSettingsPanel;
    private readonly Action<TransportControl> showBarFlyout;
    private Func<bool>? hubOpen;
    private Action<LibraryHubEntry>? navigateAlbum;
    private Action<LibraryHubEntry>? navigateArtist;

    // Lets the player menus offer Show album / Show artist while the content hub is the page behind now playing.
    // The shell calls this after the menus are composed, so the items read these when they are shown and clicked.
    internal void SetHubNavigation(Func<bool> isHubOpen, Action<LibraryHubEntry> showAlbum, Action<LibraryHubEntry> showArtist)
    {
        hubOpen = isHubOpen;
        navigateAlbum = showAlbum;
        navigateArtist = showArtist;
    }

    /// <summary>Where the queue's Show album and Show artist lead: nowhere while the hub is not behind the player.</summary>
    internal QueueNavigation QueueNavigation => hubOpen?.Invoke() == true ? new(navigateAlbum, navigateArtist) : new(null, null);

    internal PlayerMenus(PlayerViewModel model, IntPtr owner, Action showVideoPanel, Action showSettingsPanel,
        Action<TransportControl> showBarFlyout)
    {
        this.model = model;
        this.owner = owner;
        this.showVideoPanel = showVideoPanel;
        this.showSettingsPanel = showSettingsPanel;
        this.showBarFlyout = showBarFlyout;
        flyouts.AddRange(new FlyoutBase[] { Options, Context, Aspect, Tracks, Subtitles, Speed, Quality });
        AddSpeedItems(Speed.Items);
        AddQualityItems(Quality.Items);
        subtitleFlyout = new SubtitleFlyout(model, Subtitles);
        updates.Add(subtitleFlyout.Refresh);
        AddTracks(Tracks.Items);
        Compose(Options.Items, context: false);
        Compose(Context.Items, context: true);
        AddAspectItems(Aspect.Items);
        model.PropertyChanged += OnChanged;
        Options.Opening += (_, _) => { _ = model.RefreshDiscAvailabilityAsync(); _ = model.RefreshEqualiserStatusAsync(); };
        Context.Opening += (_, _) => { _ = model.RefreshDiscAvailabilityAsync(); _ = model.RefreshEqualiserStatusAsync(); };
        // Closed menus are not kept up to date: each song would mean hundreds of items to go through many times over.
        foreach (var flyout in flyouts) flyout.Opening += (_, _) => { model.RefreshVisualiserPresets(); Refresh(); };
    }

    internal void SetVisibleControls(TransportControl controls)
    {
        if (visibleControls == controls) return;
        visibleControls = controls;
        RefreshSoon();
    }

    internal void Hide()
    {
        foreach (var flyout in flyouts) flyout.Hide();
    }

    private void Compose(IList<MenuFlyoutItemBase> items, bool context)
    {
        ComposeOpenAndPlayback(items, context);
        AddSeparator(items);
        ComposeShareAndFile(items, context);
        AddSeparator(items);
        ComposeShowMore(items, context);
    }

    // The right-click menu always behaves as if every bar control were in overflow.
    private bool OnBar(TransportControl control, bool context) => !context && visibleControls.HasFlag(control);

    // Ends a group of overflow entries. The separator shows only while at least one entry in the group is visible.
    private void AddSeparator(IList<MenuFlyoutItemBase> items)
    {
        var group = overflowGroup.ToArray();
        overflowGroup.Clear();
        var separator = new MenuFlyoutSeparator();
        items.Add(separator);
        updates.Add(() => separator.Visibility = group.Any(i => i.Visibility == Visibility.Visible).ToVisibility());
    }

    private void ComposeOpenAndPlayback(IList<MenuFlyoutItemBase> items, bool context)
    {
        // Open >, hidden from the overflow while the Open button is on the bar. Uses the shared open icons and labels.
        var openSub = Submenu(items, Strings.Get("Menu_Open.Text"), Icons.Open, () => model.CanOpenSource,
            () => !OnBar(TransportControl.Open, context));
        overflowGroup.Add(openSub);
        Add(openSub.Items, Strings.Get("Menu_Open_Files.Text"), Icons.OpenFiles, model.OpenFilesCommand, enabled: () => model.CanOpenSource, shortcut: "openFiles");
        Add(openSub.Items, Strings.Get("Menu_Open_Folder.Text"), Icons.OpenFolder, model.OpenFolderCommand, enabled: () => model.CanOpenSource);
        Add(openSub.Items, Strings.Get("Menu_Open_Url.Text"), Icons.OpenUrl, model.RequestStreamCommand, enabled: () => model.CanOpenSource);
        Add(openSub.Items, Strings.Get("Menu_Open_Audio_Cd.Text"), Icons.AudioCd, model.OpenAudioCdCommand,
            enabled: () => model.CanOpenSource, visible: () => model.HasAudioCd);
        Add(openSub.Items, Strings.Get("Menu_Open_Dvd.Text"), Icons.Dvd, model.OpenDvdCommand,
            enabled: () => model.CanOpenSource, visible: () => model.HasDvd);

        // Bar overflow, ordered left, centre, right. Each entry shows only while its control is off the bar.
        // Seek entries are playback controls, so they only appear in the ... menu
        if (!context)
        {
            AddBarOverflow(items, Strings.Get("Transport_SeekBack.AutomationProperties.Name"), "\uED3C", model.SeekBackCommand,
                () => model.CanSeek, TransportControl.SkipBack);
            AddBarOverflow(items, Strings.Get("Transport_SeekForward.AutomationProperties.Name"), "\uED3D", model.SeekForwardCommand,
                () => model.CanSeek, TransportControl.SkipForward);
        }
        AddBarOverflow(items, Strings.Get("Menu_Chapters.Text"), "\uE8FD", null,
            () => model.HasChapters, TransportControl.Chapters, () => showBarFlyout(TransportControl.Chapters), context);
        ComposeDisc(items);
        AddBarOverflow(items, Strings.Get("Menu_Time_Display.Text"), "\uE916", model.ToggleTimeDisplayCommand,
            () => true, TransportControl.Time, context: context);
        AddSeparator(items);

        AddBarOverflow(items, Strings.Get("Transport_Volume.AutomationProperties.Name"), "\uE767", null,
            () => model.CanSetVolume, TransportControl.Volume, () => showBarFlyout(TransportControl.Volume), context);
        var aspectOverflow = Submenu(items, Strings.Get("Menu_Aspect_Ratio.Text"), "\uE799", () => model.CanSetVideoFit,
            () => !OnBar(TransportControl.Fit, context));
        updates.Add(() => ((FontIcon)aspectOverflow.Icon).Glyph = model.VideoFitGlyph);
        AddAspectItems(aspectOverflow.Items);
        overflowGroup.Add(aspectOverflow);
        var fullScreen = AddBarOverflow(items, Strings.Get("Vm_Fullscreen.Text"), "\uE740", model.ToggleFullScreenCommand,
            () => model.CanFullScreen, TransportControl.FullScreen, context: context);
        updates.Add(() => fullScreen.KeyboardAcceleratorTextOverride = ShortcutStore.TextOf("fullScreen"));
        var compactOverlay = AddBarOverflow(items, Strings.Get("Controls_Name_CompactOverlay"), Icons.CompactOverlay, model.ToggleCompactOverlayCommand,
            () => model.CanFullScreen, TransportControl.CompactOverlay, context: context);
        updates.Add(() => compactOverlay.KeyboardAcceleratorTextOverride = ShortcutStore.TextOf("compactOverlay"));
        AddBarOverflow(items, Strings.Get("Menu_Settings.Text"), "\uE713", null,
            () => true, TransportControl.Settings, showSettingsPanel, context);
        AddBarOverflow(items, Strings.Get("Menu_Subtitles.Text"), "\uED1E", null,
            () => model.CanShowTracks, TransportControl.Tracks, () => showBarFlyout(TransportControl.Tracks), context);
        AddToggle(items, Strings.Get("Menu_Lyrics.Text"), "\uF12E", model.ToggleSidebarCommand, () => model.ShowLyrics,
            () => model.CanShowSidebar, () => ExtensionRegistry.HasSidebar, control: TransportControl.Lyrics, context: context);
        AddToggle(items, Strings.Get("Menu_Queue.Text"), "\uE90B", model.ToggleQueueCommand, () => model.ShowQueue,
            () => model.HasMedia, () => true, control: TransportControl.Queue, shortcut: "queue", context: context);
        AddSeparator(items);

        var qualityMenu = Submenu(items, Strings.Get("Menu_Quality.Text"), Icons.Quality, () => model.CanChooseQuality,
            () => !OnBar(TransportControl.Quality, context));
        overflowGroup.Add(qualityMenu);
        AddQualityItems(qualityMenu.Items);
        var speedMenu = Submenu(items, Strings.Get("Menu_Playback_Speed.Text"), "\uEC57", () => model.CanChangeSpeed,
            () => !OnBar(TransportControl.Speed, context));
        overflowGroup.Add(speedMenu);
        AddSpeedItems(speedMenu.Items);
        ComposeSphere(items);
    }

    // For a 360° video that does not say it is one, or says it wrong.
    private void ComposeSphere(IList<MenuFlyoutItemBase> items)
    {
        var menu = Submenu(items, Strings.Get("Menu_Sphere.Text"), "\uE774", () => model.CanLookAround, () => model.CanLookAround);
        void Choice(string name, SphereLayout? layout) => Radio(menu.Items, Strings.Get($"Menu_Sphere_{name}.Text"), null,
            new RelayCommand(() => model.SelectSphereLayout(layout)), "", () => model.SphereLayout == layout);
        Choice("Off", null);
        foreach (var layout in Enum.GetValues<SphereLayout>()) Choice(layout.ToString(), layout);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(menu.Items, Strings.Get("Shortcuts_Name_resetView"), "\uE72C", new RelayCommand(model.ResetView),
            enabled: () => model.IsSphericalVideo, shortcut: "resetView");
    }

    private void ComposeDisc(IList<MenuFlyoutItemBase> items)
    {
        var menu = MenuIcons.Item(Strings.Get("Menu_DiscMenu.Text"), Icons.Dvd, model.OpenDiscMenu);
        var titles = new MenuFlyoutSubItem { Text = Strings.Get("Menu_DiscTitles.Text"), Icon = Icon("\uE8A9") };
        items.Add(menu);
        items.Add(titles);
        overflowGroup.Add(menu);
        overflowGroup.Add(titles);
        RiseDisc? shown = null;
        menu.Visibility = titles.Visibility = Visibility.Collapsed;
        updates.Add(() =>
        {
            if (Equals(model.Disc, shown)) return;
            shown = model.Disc;
            menu.Visibility = (shown is { HasMenu: true, InMenu: false }).ToVisibility();
            titles.Visibility = (shown?.Titles.Length > 1).ToVisibility();
            titles.Items.Clear();
            foreach (var title in shown?.Titles ?? [])
            {
                var item = new RadioMenuFlyoutItem
                {
                    Text = Strings.Format("Menu_DiscTitle.Text", title.Number, PlaybackTiming.FormatTime(title.DurationMs)),
                    IsChecked = title.Number == shown?.Title,
                    GroupName = "DiscTitles",
                };
                item.Click += (_, _) => model.PlayDiscTitle(title.Number);
                titles.Items.Add(item);
            }
        });
    }

    // Shared by the Quality submenu and the flyout of its button on the bar.
    private void AddQualityItems(IList<MenuFlyoutItemBase> items)
    {
        IReadOnlyList<RiseQuality>? shown = null;
        var choices = new List<(RadioMenuFlyoutItem Item, RiseQuality? Quality)>();
        void Choice(RiseQuality? quality)
        {
            var item = new RadioMenuFlyoutItem { Text = quality?.Name ?? "", GroupName = "Quality" + items.GetHashCode().ToString(CultureInfo.InvariantCulture) };
            item.Click += (_, _) => model.SelectQuality(quality);
            items.Add(item);
            choices.Add((item, quality));
        }
        updates.Add(() =>
        {
            if (!ReferenceEquals(shown, model.Qualities))
            {
                shown = model.Qualities;
                items.Clear();
                choices.Clear();
                Choice(null);
                foreach (var quality in shown) Choice(quality);
            }
            foreach (var (item, quality) in choices)
            {
                if (quality is null)
                    item.Text = model.IsQualityAutomatic && model.PlayingQuality is { } playing
                        ? Strings.Format("Menu_Quality_AutoNow.Text", playing.Name) : Strings.Get("Menu_Quality_Auto.Text");
                item.IsChecked = quality is null ? model.IsQualityAutomatic : !model.IsQualityAutomatic && quality == model.PlayingQuality;
            }
        });
    }

    // Shared by the Speed submenu and the Speed bar flyout, so both stay in step.
    private void AddSpeedItems(IList<MenuFlyoutItemBase> items)
    {
        foreach (var speed in PlayerViewModel.SpeedSteps)
        {
            var text = speed.ToString("0.##", CultureInfo.InvariantCulture);
            Radio(items, speed == 1 ? Strings.Get("Menu_Speed_Normal.Text") : $"{text}x", null, model.SelectSpeedCommand, text,
                () => Math.Abs(model.PlaybackSpeed - speed) < 0.01);
        }
        items.Add(new MenuFlyoutSeparator());
        AddToggle(items, Strings.Get("Menu_Preserve_Pitch.Text"), null, model.TogglePreservePitchCommand,
            () => model.IsPitchPreserved, () => model.CanChangeSpeed, () => true);
    }

    private void ComposeShareAndFile(IList<MenuFlyoutItemBase> items, bool context)
    {
        ComposeHubNavigation(items, Strings.Get("Menu_ShowAlbum.Text"), Icons.Album, () => model.Properties?.Album, () => navigateAlbum);
        ComposeHubNavigation(items, Strings.Get("Menu_ShowArtist.Text"), Icons.Artist, () => model.Properties?.Artist, () => navigateArtist);
        ComposeITunesStore(items);

        // Share
        AddBarOverflow(items, Strings.Get("Menu_Share.Text"), Icons.Share, null,
            () => model.CanShareCurrent, TransportControl.Share, ShareCurrentMedia, context);
        ComposeEmbedCode(items);
        Add(items, Strings.Get("Menu_Cast.Text"), Icons.Cast, new RelayCommand(() => Controls.AudioPanel.ShowCasting((context ? Context : Options).Target, model)),
            enabled: () => model.CanCast, visible: () => model.CanCast);
        ComposeTaste(items, context ? Context : Options);

        AddSeparator(items);

        // Open file location, Properties
        AddBarOverflow(items, Strings.Get("Menu_Open_File_Location.Text"), Icons.OpenFileLocation, model.OpenFileLocationCommand,
            () => model.CanOpenFileLocation, TransportControl.OpenFileLocation, context: context,
            visible: () => MediaSource.Allows(model.Properties?.Path, MediaActions.ShowInExplorer));
        ComposeExtensionItems(items);
    }

    // Navigation items show only while the hub owns the page and the playing item has an album or artist page to
    // open, by the rule the library menus follow (MediaSource.HasDetailsPage).
    private void ComposeHubNavigation(IList<MenuFlyoutItemBase> items, string text, string glyph, Func<string?> field, Func<Action<LibraryHubEntry>?> navigate)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = MenuIcons.Create(glyph) };
        item.Click += (_, _) => { if (model.NowPlayingEntry() is { } playing) navigate()?.Invoke(playing); };
        items.Add(item);
        overflowGroup.Add(item);

        // The answer is kept for the playing item: this runs on most of the player's property changes, and reading
        // a path as a streaming link is more than a string comparison.
        string? decidedPath = null;
        string? decidedName = null;
        var hasPage = false;
        updates.Add(() =>
        {
            var path = model.Properties?.Path;
            var name = field();
            if (path != decidedPath || name != decidedName)
            {
                decidedPath = path;
                decidedName = name;
                hasPage = MediaSource.HasDetailsPage(path, name);
            }
            item.Visibility = (hasPage && navigate() is not null && (hubOpen?.Invoke() ?? false)).ToVisibility();
        });
    }

    private void ComposeEmbedCode(IList<MenuFlyoutItemBase> items)
    {
        var item = MenuIcons.Item(Strings.Get("Menu_CopyEmbedCode"), Icons.Code, () => { if (model.Properties?.Path is { } path) EmbedCode.Copy(path, ofAlbum: false, model); });
        items.Add(item);
        string? decidedPath = null;
        item.Visibility = Visibility.Collapsed;
        updates.Add(() =>
        {
            if (model.Properties?.Path is var path && path == decidedPath) return;
            decidedPath = path;
            item.Visibility = EmbedCode.CanCopy(path).ToVisibility();
        });
    }

    // What the items offer depends on what was said of the song before, so they are made each time the menu opens.
    private void ComposeTaste(IList<MenuFlyoutItemBase> items, MenuFlyout menu)
    {
        AddSeparator(items);
        var place = items[^1];
        var shown = new List<MenuFlyoutItemBase>();
        menu.Opening += (_, _) =>
        {
            foreach (var old in shown) items.Remove(old);
            shown.Clear();
            if (model.NowPlayingEntry() is { } playing) SongTasteMenu.AddTo(shown, playing, model);
            var at = items.IndexOf(place) + 1;
            foreach (var item in shown) items.Insert(at++, item);
        };
    }

    private void ComposeITunesStore(IList<MenuFlyoutItemBase> items)
    {
        var item = new MenuFlyoutItem { Text = Strings.Get("Menu_ShowInITunesStore.Text"), Icon = MenuIcons.Create(Icons.OpenInNewWindow) };
        item.Click += (_, _) => { if (model.Properties?.Path is { } path) ITunesStore.Show(path, model); };
        items.Add(item);
        overflowGroup.Add(item);
        updates.Add(() => item.Visibility = ITunesStore.CanShow(model.Properties?.Path).ToVisibility());
    }

    // Extensions load in the background, so their menu items are added after the menus are first composed.
    internal void RebuildExtensionItems()
    {
        foreach (var flyout in new[] { Options, Context })
        {
            foreach (var item in extensionItems.Where(flyout.Items.Contains).ToArray())
                flyout.Items.Remove(item);
        }
        extensionItems.Clear();
        ComposeExtensionItems(Options.Items);
        ComposeExtensionItems(Context.Items);
        RefreshSoon();
    }

    private void ComposeExtensionItems(IList<MenuFlyoutItemBase> items)
    {
        foreach (var (host, item) in ExtensionMenuRegistry.Items)
        {
            var entry = (host, item);
            // Extension actions (properties, convert) work on the playing file, so streamed media does not offer them.
            Add(items, item.Title, item.Glyph ?? "\uE8A5", new RelayCommand(() => model.RunExtensionRequest(() => entry.host.Invoke(entry.item.Command, CurrentPathPayload(model)))),
                enabled: () => model.CanOpenFileLocation, shortcutText: () => ExtensionMenuRegistry.ShortcutText(entry.item.Shortcut));
            extensionItems.Add(items[^1]);
        }
    }

    // Extension menu items act on the file that is playing, so the path is sent with the request.
    private static System.Text.Json.JsonElement? CurrentPathPayload(PlayerViewModel model) =>
        System.Text.Json.JsonSerializer.SerializeToElement(new PathPayload(model.CurrentFilePath ?? ""), AppJsonContext.Default.PathPayload);

    private void ComposeShowMore(IList<MenuFlyoutItemBase> items, bool context)
    {
        // Show more options >
        var moreSub = Submenu(items, Strings.Get("Menu_Show_More.Text"), "\uE712", () => true);
        // Effects that need the audio are greyed out, with the reason, rather than vanishing.
        Add(moreSub.Items, Strings.Get("Menu_EffectsUnavailable.Text"), "\uE946", enabled: () => false,
            visible: () => model.AreEffectsUnavailable, allowDisabled: true);
        Add(moreSub.Items, Strings.Get("Menu_Video_Settings.Text"), "\uE714", new RelayCommand(ShowVideoSettingsFlyout),
            enabled: () => model.CanUseAdvanced);
        Add(moreSub.Items, Strings.Get("Menu_Open_With.Text"), Icons.OpenWith, new RelayCommand(OpenCurrentWith),
            enabled: () => model.CanOpenFileLocation);
        moreSub.Items.Add(new MenuFlyoutSeparator());

        // Visuals >
        var visuals = Submenu(moreSub.Items, Strings.Get("Menu_Visuals.Text"), "\uEDA8", () => model.CanVisualise,
            () => (model.CanVisualise && model.Properties?.IsVideo != true) || model.AreEffectsUnavailable,
            allowDisabled: true);
        AddToggle(visuals.Items, Strings.Get("Menu_Visualiser_Mode.Text"), null, model.ToggleVisualiserModeCommand,
            () => model.VisualiserMode, () => model.CanVisualise, () => true);
        visuals.Items.Add(new MenuFlyoutSeparator());
        foreach (var (label, effect) in new[]
        {
            (Strings.Get("Menu_No_Visualiser.Text"), AudioVisualisation.AlbumArt),
            (Strings.Get("Menu_Bars.Text"), AudioVisualisation.Bars),
            (Strings.Get("Menu_Waves.Text"), AudioVisualisation.Ambience),
            (Strings.Get("Menu_Alchemy.Text"), AudioVisualisation.Alchemy),
            (Strings.Get("Menu_Panoptic.Text"), AudioVisualisation.Plenoptic)
        })
            Radio(visuals.Items, label, null, model.ChangeVisualisationCommand, effect.ToString(),
                () => model.Visualisation == effect);

        // The listener's presets, which come and go.
        var firstPreset = visuals.Items.Count;
        VisualiserPreset[] shown = [];
        updates.Add(() =>
        {
            if (!ReferenceEquals(shown, model.VisualiserPresets))
            {
                foreach (var _ in shown) visuals.Items.RemoveAt(firstPreset);
                shown = model.VisualiserPresets;
                for (var i = 0; i < shown.Length; i++)
                    visuals.Items.Insert(firstPreset + i, new RadioMenuFlyoutItem
                    {
                        Text = shown[i].Name,
                        Command = model.ChooseVisualiserPresetCommand,
                        CommandParameter = shown[i].Id,
                        GroupName = visuals.Items.GetHashCode().ToString(CultureInfo.InvariantCulture)
                    });
            }
            for (var i = 0; i < shown.Length; i++)
                ((RadioMenuFlyoutItem)visuals.Items[firstPreset + i]).IsChecked = shown[i].Id == model.CurrentVisualiserPreset;
        });
        visuals.Items.Add(new MenuFlyoutSeparator());
        visuals.Items.Add(new MenuFlyoutItem { Text = Strings.Get("Menu_Add_Visualiser.Text"), Command = model.AddVisualiserCommand });

        // Sound profile >
        var soundProfile = Submenu(moreSub.Items, Strings.Get("Menu_Sound_Profile.Text"), "\uE9E9", () => model.CanUseAdvanced,
            () => model.CanUseAdvanced || model.AreEffectsUnavailable, allowDisabled: true);
        var presetItems = new List<MenuFlyoutItemBase>();
        foreach (var (label, profile) in new[]
        {
            (Strings.Get("Menu_Profile_Off.Text"), SoundProfile.Off), (Strings.Get("Menu_Profile_Flat.Text"), SoundProfile.Flat), (Strings.Get("Menu_Profile_Bass.Text"), SoundProfile.BassBoost),
            (Strings.Get("Menu_Profile_Vocal.Text"), SoundProfile.Vocal), (Strings.Get("Menu_Profile_Treble.Text"), SoundProfile.TrebleBoost),
            (Strings.Get("Menu_Profile_Night.Text"), SoundProfile.NightMode), (Strings.Get("Menu_Profile_Cinema.Text"), SoundProfile.Cinema)
        })
        {
            var before = soundProfile.Items.Count;
            Radio(soundProfile.Items, label, null, model.SelectSoundProfileCommand, profile.ToString(),
                () => model.SoundProfile == profile);
            presetItems.AddRange(soundProfile.Items.Skip(before));
        }
        var eqSep = new MenuFlyoutSeparator();
        soundProfile.Items.Add(eqSep);
        updates.Add(() =>
        {
            var installed = model.IsEqualiserInstalled;
            var presetVisibility = installed.ToVisibility();
            foreach (var item in presetItems) item.Visibility = presetVisibility;
            eqSep.Visibility = presetVisibility;
        });
        Add(soundProfile.Items, Strings.Get("Menu_Equaliser.Text"), "\uE9E9", model.OpenEqualiserCommand,
            enabled: () => model.IsEqualiserInstalled, visible: () => model.IsEqualiserInstalled, shortcut: "equaliser");
        Add(soundProfile.Items, Strings.Get("Menu_Install_Equaliser.Text"), "\uE896", model.InstallEqualiserCommand,
            enabled: () => true, visible: () => !model.IsEqualiserInstalled);

        // Take snapshot > & Convert...
        var snapshotSub = Submenu(moreSub.Items, Strings.Get("Menu_Take_Snapshot.Text"), "\uE722", () => model.CanSetVideoFit && model.CanUseAdvanced);
        Add(snapshotSub.Items, Strings.Get("Menu_Copy_Clipboard.Text"), "\uE8C8", model.CopySnapshotCommand,
            enabled: () => model.CanSetVideoFit && model.CanUseAdvanced);
        Add(snapshotSub.Items, Strings.Get("Menu_Save_As.Text"), "\uE74E", model.SaveSnapshotAsCommand,
            enabled: () => model.CanSetVideoFit && model.CanUseAdvanced, shortcut: "snapshot");

        // MPV tools items, moved directly into Show more options. Hidden unless advanced mode is available.
        moreSub.Items.Add(new MenuFlyoutSeparator());
        var advancedSub = Submenu(moreSub.Items, Strings.Get("Menu_Advanced_Features.Text"), "\uE90F", () => model.CanUseAdvanced,
            () => model.CanUseAdvanced || model.AreEffectsUnavailable, allowDisabled: true);
        var pluginsMenu = Submenu(advancedSub.Items, Strings.Get("Menu_Mpv_Plugins.Text"), "\uE74C", () => model.CanUseAdvanced);
        Add(pluginsMenu.Items, Strings.Get("Menu_Add_Mpv_Plugin.Text"), "\uE710", model.AddMpvPluginCommand);
        Add(pluginsMenu.Items, Strings.Get("Menu_Open_Plugins_Folder.Text"), "\uE838", model.OpenMpvPluginsFolderCommand);
        foreach (var group in AdvancedPlaybackActions.All.Where(IsMpvToolAction).GroupBy(action => action.Group))
        {
            var submenu = Submenu(advancedSub.Items, GroupTitle(group.Key), group.First().Glyph,
                () => model.CanUseAdvanced && group.Any(a => model.CanRunAdvancedAction(a)));
            foreach (var action in group)
                Add(submenu.Items, Strings.Get(action.Label + ".Text"), action.Glyph, model.RunAdvancedActionCommand, action,
                    () => model.CanRunAdvancedAction(action));
            if (group.Key == "Frames and repeat")
                Add(submenu.Items, Strings.Get("Menu_Clear_Ab_Loop.Text"), "\uE8EE", model.ClearAbLoopCommand,
                    enabled: () => model.CanUseAdvanced);
        }
        Add(advancedSub.Items, Strings.Get("Menu_Console.Text"), "\uE756", model.RequestAdvancedConsoleCommand);
    }

    private void ShareCurrentMedia() => model.Run(ShareCurrent);

    internal Task ShareCurrent()
    {
        var properties = model.Properties;
        return string.IsNullOrEmpty(properties?.Path)
            ? Task.CompletedTask
            : model.ShareMediaAsync(properties.Path, properties.Title ?? "", properties.Artist ?? "");
    }

    private static string GroupTitle(string group) => group switch
    {
        "Tracks and chapters" => Strings.Get("Menu_Group_Tracks.Text"),
        "Subtitles and audio" => Strings.Get("Menu_Group_Subs_Audio.Text"),
        "Video adjustments" => Strings.Get("Menu_Group_Video.Text"),
        "Frames and repeat" => Strings.Get("Menu_Group_Frames.Text"),
        _ => group
    };

    private static bool IsMpvToolAction(AdvancedPlaybackAction action) =>
        action.Group != "Video adjustments" && action.Group != "Tracks and chapters" && action.Group != "Subtitles and audio" &&
        action.Label is not ("Action_Toggle_Sub_Visibility" or "Action_Larger_Subs" or "Action_Smaller_Subs") &&
        action.Command is not ("cycle mute" or "set loop-file inf" or "set loop-file no" or "cycle aid" or "cycle sid" or "set sid auto" or "set sid no");

    private void ShowVideoSettingsFlyout() => showVideoPanel();

    private void OpenCurrentWith() => new WindowsMediaPropertyStorage(owner).OpenWithDialog(model.CurrentFilePath);

    private void ShowCustomAspectFlyout()
    {
        var anchor = Context.Target ?? Options.Target;
        if (anchor?.XamlRoot == null) return;
        CustomAspectFlyout.Show(model, anchor);
    }

    private void AddSubtitleMenu(IList<MenuFlyoutItemBase> items)
    {
        object? previousSubtitles = null;
        void Rebuild()
        {
            items.Clear();
            if (model.CanSelectSubtitleTracks)
            {
                FillTracks(items, model.SubtitleTracks, model.SelectSubtitleTrackCommand);
                items.Add(new MenuFlyoutSeparator());
            }
            var load = new MenuFlyoutItem
            {
                Text = Strings.Get("Menu_Load_Subtitle.Text"),
                Icon = Icon("\uE8B7"),
                Command = model.LoadExternalSubtitleCommand
            };
            items.Add(load);
        }
        Rebuild();
        updates.Add(() =>
        {
            if (!ReferenceEquals(previousSubtitles, model.SubtitleTracks))
            {
                previousSubtitles = model.SubtitleTracks;
                Rebuild();
            }
        });
    }

    private readonly SubtitleFlyout subtitleFlyout;

    private void AddAudioTrackMenu(IList<MenuFlyoutItemBase> items, bool withIcons = true)
    {
        object? previousAudio = null;
        updates.Add(() =>
        {
            if (!ReferenceEquals(previousAudio, model.AudioTracks))
            {
                previousAudio = model.AudioTracks;
                FillTracks(items, model.AudioTracks, model.SelectAudioTrackCommand, withIcons: withIcons);
                items.Insert(1, new MenuFlyoutSeparator());
            }
        });
    }

    private void AddTracks(IList<MenuFlyoutItemBase> items)
    {
        var audio = Submenu(items, Strings.Get("Menu_Audio_Track.Text"), "\uED1F", () => model.CanSelectAudioTracks);
        var subtitles = Submenu(items, Strings.Get("Menu_Subtitles.Text"), "\uED1E", () => model.CanUseAdvanced);
        AddAudioTrackMenu(audio.Items);
        AddSubtitleMenu(subtitles.Items);
    }

    private static void FillTracks(IList<MenuFlyoutItemBase> items, IReadOnlyList<PlaybackTrack> tracks, ICommand command, bool includeOff = true, bool withIcons = true)
    {
        items.Clear();
        var group = Guid.NewGuid().ToString();
        if (includeOff)
        {
            items.Add(new RadioMenuFlyoutItem
            {
                Text = Strings.Get("Menu_Off.Text"), IsChecked = !tracks.Any(track => track.IsSelected),
                Command = command, CommandParameter = "no", GroupName = group
            });
        }
        foreach (var track in tracks)
            items.Add(new RadioMenuFlyoutItem
            {
                Text = track.Label, Icon = withIcons ? Icon("\uED1F") : null, IsChecked = track.IsSelected,
                Command = command, CommandParameter = track.Id.ToString(CultureInfo.InvariantCulture),
                GroupName = group
            });
    }

    // Shared icon factory routes media-font glyphs (play, playlist, CD, album) to the right font.
    private static FontIcon Icon(string glyph) => MenuIcons.Create(glyph);

    // A shortcut is given by the id of its action, as the user chooses the key.
    private void Add(IList<MenuFlyoutItemBase> items, string text, string glyph, ICommand? command = null,
        object? parameter = null, Func<bool>? enabled = null, Action<MenuFlyoutItem>? update = null,
        Func<bool>? visible = null, bool allowDisabled = false, string? shortcut = null, Func<string?>? shortcutText = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Icon(glyph), Command = command, CommandParameter = parameter };
        items.Add(item);
        updates.Add(() =>
        {
            var isEnabled = enabled?.Invoke() ?? true;
            var isVisible = visible?.Invoke() ?? true;
            var keys = shortcutText?.Invoke() ?? (shortcut is null ? null : ShortcutStore.TextOf(shortcut));
            if (keys != null) item.KeyboardAcceleratorTextOverride = keys;
            item.IsEnabled = isEnabled;
            item.Visibility = (isVisible && (allowDisabled || isEnabled)).ToVisibility();
            update?.Invoke(item);
        });
    }

    private MenuFlyoutItem AddBarOverflow(IList<MenuFlyoutItemBase> items, string text, string glyph, ICommand? command,
        Func<bool> enabled, TransportControl control, Action? action = null, bool context = false, Func<bool>? visible = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Icon(glyph), Command = command };
        if (action != null) item.Click += (_, _) => action();
        items.Add(item);
        overflowGroup.Add(item);
        updates.Add(() =>
        {
            item.IsEnabled = enabled();
            item.Visibility = ((visible?.Invoke() ?? true) && !OnBar(control, context)).ToVisibility();
        });
        return item;
    }

    private void AddToggle(IList<MenuFlyoutItemBase> items, string text, string? glyph, ICommand command,
        Func<bool> isChecked, Func<bool> enabled, Func<bool> visible, bool allowDisabled = false, TransportControl? control = null, string? shortcut = null, bool context = false)
    {
        var toggle = new ToggleMenuFlyoutItem { Text = text, Icon = glyph != null ? Icon(glyph) : null, Command = command };
        items.Add(toggle);
        if (control != null) overflowGroup.Add(toggle);
        updates.Add(() =>
        {
            if (shortcut != null) toggle.KeyboardAcceleratorTextOverride = ShortcutStore.TextOf(shortcut);
            var isEnabled = enabled();
            toggle.IsChecked = isChecked();
            toggle.IsEnabled = isEnabled;
            toggle.Visibility = (visible() && (allowDisabled || isEnabled) && (control is not { } c || !OnBar(c, context))).ToVisibility();
        });
    }

    // A disabled submenu is hidden unless allowDisabled, which shows it greyed out instead.
    private MenuFlyoutSubItem Submenu(IList<MenuFlyoutItemBase> items, string text, string? glyph, Func<bool>? enabled = null,
        Func<bool>? visible = null, bool allowDisabled = false)
    {
        var item = new MenuFlyoutSubItem { Text = text, Icon = glyph != null ? Icon(glyph) : null };
        items.Add(item);
        updates.Add(() =>
        {
            var isEnabled = enabled?.Invoke() ?? true;
            var isVisible = visible?.Invoke() ?? true;
            item.IsEnabled = isEnabled;
            item.Visibility = (isVisible && (allowDisabled || isEnabled)).ToVisibility();
        });
        return item;
    }

    // Shared by the Aspect ratio submenu and the standalone zoom-to-fill flyout.
    private void AddAspectItems(IList<MenuFlyoutItemBase> items)
    {
        Radio(items, Strings.Get("Menu_Aspect_Fit.Text"), null, model.SelectVideoFitCommand, VideoFitMode.Fit.ToString(),
            () => model.FitMode == VideoFitMode.Fit);
        Radio(items, Strings.Get("Menu_Aspect_Fill.Text"), null, model.SelectVideoFitCommand, VideoFitMode.Fill.ToString(),
            () => model.FitMode == VideoFitMode.Fill);
        items.Add(new MenuFlyoutSeparator());
        var auto = AdvancedPlaybackActions.All.First(a => a.Label == "Action_Aspect_Auto");
        AspectRadio(items, Strings.Get("Action_Aspect_Auto.Text"), model, auto, "-1");
        foreach (var action in AdvancedPlaybackActions.All.Where(a => a.Group == "Video adjustments" && a.Label.StartsWith("Action_Aspect_", StringComparison.Ordinal) && a.Label != "Action_Aspect_Auto" && a.Label != "Action_Aspect_Custom"))
            AspectRadio(items, Strings.Get(action.Label + ".Text"), model, action, action.Command["set video-aspect-override ".Length..]);
        var custom = new MenuFlyoutItem { Text = Strings.Get("Menu_Aspect_Custom.Text"), Command = new RelayCommand(ShowCustomAspectFlyout) };
        items.Add(custom);
        updates.Add(() => custom.IsEnabled = model.CanSetVideoFit);
    }

    private void AspectRadio(IList<MenuFlyoutItemBase> items, string text, PlayerViewModel model, AdvancedPlaybackAction action, string value)
    {
        var item = new RadioMenuFlyoutItem
        {
            Text = text,
            Command = model.RunAdvancedActionCommand,
            CommandParameter = action,
            GroupName = items.GetHashCode().ToString(CultureInfo.InvariantCulture)
        };
        items.Add(item);
        updates.Add(() => item.IsChecked = model.AspectOverride == value);
    }

    private RadioMenuFlyoutItem Radio(IList<MenuFlyoutItemBase> items, string text, string? glyph, ICommand command, string parameter, Func<bool> selected)
    {
        var item = new RadioMenuFlyoutItem
        {
            Text = text,
            Icon = glyph != null ? Icon(glyph) : null,
            Command = command,
            CommandParameter = parameter,
            GroupName = items.GetHashCode().ToString(CultureInfo.InvariantCulture)
        };
        items.Add(item);
        updates.Add(() => item.IsChecked = selected());
        return item;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.Duration) or nameof(PlayerViewModel.Elapsed)
            or nameof(PlayerViewModel.LoadedFraction))
            return;
        RefreshSoon();
    }

    private bool isRefreshQueued;

    private void RefreshSoon()
    {
        if (isRefreshQueued || !flyouts.Exists(flyout => flyout.IsOpen)) return;
        isRefreshQueued = Options.DispatcherQueue.TryEnqueue(() =>
        {
            isRefreshQueued = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        foreach (var update in updates) update();
    }
    public void Dispose() => model.PropertyChanged -= OnChanged;
}
