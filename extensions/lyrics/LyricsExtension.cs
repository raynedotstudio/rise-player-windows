using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Rise.Player.Extensions;

[assembly: RiseExtension(typeof(Rise.Lyrics.LyricsExtension))]

namespace Rise.Lyrics;

// Lyrics requests the player can make. Each takes and returns JSON, so the player holds no lyrics types.
public sealed class LyricsExtension : IRiseExtension, ILyricsPanelHost
{
    // Player events and slots this extension uses. They are the player's contract, not lyrics-specific names.
    private const string PlayerCurrentMedia = "player.currentMedia";
    private const string PlayerPosition = "player.position";
    private const string PlayerSidebarVisibility = "player.sidebarVisibility";
    private const string PlayerSidebarPanel = "player.sidebarPanel";
    private const string PlayerSidebarCapability = "player.sidebar";
    private const string PlayerCloseSidebar = "player.closeSidebar";
    private const string PlayerSidebarPinned = "player.sidebarPinned";
    private const string PlayerToggleSidebarPin = "player.toggleSidebarPin";
    private const string PlayerSeek = "player.seek";
    private const string PlayerBeat = "player.beat";

    private LyricsView? view;
    private Microsoft.UI.Dispatching.DispatcherQueue? ui;
    private IExtensionHost? player;
    private (Action<bool> Listen, Func<double, double> Next) beat;
    private LyricsCore? core;
    private LyricsLoader? loader;
    private LyricsState state = LyricsState.Empty;
    // Read by the panel on every frame and set by whichever thread the player reports on.
    private readonly PlaybackClock clock = new();
    private LyricsSettings settings = new();
    private bool isOpen;
    // Null until the player has said.
    private bool? isPinned;
    private JsonElement? currentMedia;
    private string loadedMediaKey = "";

    public void Initialize(IExtensionHost host)
    {
        player = host;
        core = new LyricsCore(host);
        loader = new LyricsLoader(core);
        settings = LyricsSettings.Load(host.DataFolder);

        host.Handle("lyrics.settings.get", _ => Task.FromResult<JsonElement?>(WriteSettings()));

        host.Handle("lyrics.fonts.get", payload =>
        {
            var family = ReadString(payload, "family");
            if (string.IsNullOrEmpty(family) && payload is { } p && !p.TryGetProperty("family", out _))
                family = settings.FontFamily;
            var families = SystemFonts.GetFamilies();
            var weights = SystemFonts.GetWeights(family);
            return Task.FromResult<JsonElement?>(LyricsJson.Element(new()
            {
                ["families"] = LyricsJson.Node(families),
                ["weights"] = JsonSerializer.SerializeToNode(weights, LyricsJson.Default.IReadOnlyListWeightOption),
            }));
        });

        // Lets the player offer the lyrics sidebar before the view exists. The view is created lazily on first open.
        host.Handle(PlayerSidebarCapability, _ => Task.FromResult<JsonElement?>(null));

        // The host owns the settings controls and sends each change here, so the extension stays the single store.
        host.Handle("lyrics.settings.set", payload =>
        {
            if (payload is not { } p) return Task.FromResult<JsonElement?>(WriteSettings());
            var reloadNeeded = ApplySettingsPatch(p);
            settings.Save();
            ApplySettingsToView(reloadNeeded);
            return Task.FromResult<JsonElement?>(WriteSettings());
        });

        // Runs off the UI thread, so the view is refreshed when it next opens or immediately if UI dispatcher exists.
        host.Handle("lyrics.settings.reset", _ =>
        {
            settings.ResetToDefaults();
            settings.Save();
            ApplySettingsToView(reloadNeeded: true);
            return Task.FromResult<JsonElement?>(WriteSettings());
        });

        // The view is a WinUI element, so it is created on the first sidebar open, which the player raises on the UI thread.
        host.Subscribe(PlayerSidebarVisibility, payload =>
        {
            var open = payload is { } p && p.TryGetProperty("open", out var o) && o.GetBoolean();
            if (view == null && open)
            {
                // The panel is created on the UI thread, so its dispatcher is captured here for background loads.
                ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                beat = host.Take(PlayerBeat) is ValueTuple<Action<bool>, Func<double, double>> given ? given : (_ => { }, _ => 0);
                view = new LyricsView(this);
                view.ShowPinned(isPinned);
                host.AttachView(PlayerSidebarPanel, view.Root);
                view.Show(state);
            }
            isOpen = open;
            view?.SetOpen(open);
            if (open) _ = LoadCurrentMediaAsync();
        });

        host.Subscribe(PlayerSidebarPinned, payload =>
        {
            isPinned = payload is { } p && p.TryGetProperty("pinned", out var pinned) && pinned.ValueKind == JsonValueKind.True;
            OnUi(panel => panel.ShowPinned(isPinned));
        });

        // Lyrics are only fetched while the panel is open, so a closed panel costs no file or network work.
        host.Subscribe(PlayerCurrentMedia, payload =>
        {
            // The next song starts at its beginning, before the player has said so.
            if (currentMedia is { } last && ReadString(last, "path") != ReadString(payload, "path"))
                lock (clock) clock.Reset(Now);
            currentMedia = payload;
            if (isOpen) _ = LoadCurrentMediaAsync();
        });

        // The player reports its position every 500 ms; the clock fills in the time between.
        host.Subscribe(PlayerPosition, payload =>
        {
            if (payload is not { } p || !p.TryGetProperty("positionMs", out var ms)) return;
            var isPlaying = p.TryGetProperty("playing", out var playing) && playing.ValueKind == JsonValueKind.True;
            lock (clock) clock.Sample(ms.GetInt64(), isPlaying, Now);
            if (isOpen) OnUi(panel => panel.OnPlaybackChanged());
        });

        host.Handle("lyrics.load", async payload =>
        {
            await LoadAsync(payload);
            return LyricsJson.Element(new() { ["plainText"] = loader!.PlainText, ["lineCount"] = loader!.RowCount });
        });

        host.Handle("lyrics.plainText", _ => Task.FromResult<JsonElement?>(LyricsJson.Element(new() { ["text"] = loader!.PlainText })));

        // Single-provider lookup for other extensions (such as the metadata manager). Does not touch the panel or the loaded track.
        host.Handle("lyrics.fetchOnline", payload => FetchOnlineAsync(payload));

        host.Handle("lyrics.parse", payload => core.ParseAsync(ReadString(payload, "text")));

        // Read-only local lyrics lookup for library search indexing (does not affect active playback state).
        host.Handle("lyrics.readLocal", async payload =>
        {
            var path = ReadString(payload, "path");
            if (string.IsNullOrWhiteSpace(path)) return null;
            var words = (await core.ReadAsync(path).ConfigureAwait(false)).Text;
            if (words.Length == 0) return null;
            var plain = string.Join(" ", words.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return LyricsJson.Element(new() { ["text"] = plain });
        });
    }

    private bool ApplySettingsPatch(JsonElement p)
    {
        var reloadNeeded = false;
        if (TryGetBool(p, "internetFallback", out var fallback) && fallback != settings.InternetFallback)
        {
            settings.InternetFallback = fallback;
            reloadNeeded = true;
        }
        if (TryGetBool(p, "internetUntimed", out var untimed) && untimed != settings.InternetUntimed)
        {
            settings.InternetUntimed = untimed;
            reloadNeeded = true;
        }
        if (TryGetBool(p, "unison", out var unison) && unison != settings.Unison)
        {
            settings.Unison = unison;
            reloadNeeded = true;
        }
        if (TryGetBool(p, "lrcmux", out var lrcmux) && lrcmux != settings.Lrcmux)
        {
            settings.Lrcmux = lrcmux;
            reloadNeeded = true;
        }
        if (TryGetBool(p, "lrclib", out var lrclib) && lrclib != settings.Lrclib)
        {
            settings.Lrclib = lrclib;
            reloadNeeded = true;
        }
        if (TryGetBool(p, "embed", out var embed)) settings.Embed = embed;
        if (TryGetString(p, "fontFamily", out var family)) settings.FontFamily = family;
        if (TryGetNumber(p, "fontSize", out var size))
            settings.FontSize = Math.Clamp(size, LyricsSettings.MinFontSize, LyricsSettings.MaxFontSize);
        if (TryGetString(p, "fontWeight", out var weight)) settings.FontWeight = weight;
        if (TryGetString(p, "textAlignment", out var alignment)) settings.TextAlignment = alignment;
        if (TryGetNumber(p, "lineSpacing", out var spacing))
            settings.LineSpacing = Math.Clamp(spacing, LyricsSettings.MinLineSpacing, LyricsSettings.MaxLineSpacing);
        if (TryGetBool(p, "wordSync", out var wordSync)) settings.WordSync = wordSync;
        if (TryGetBool(p, "fadeInactiveLines", out var fade)) settings.FadeInactiveLines = fade;
        if (TryGetBool(p, "showCredits", out var showCredits) && showCredits != settings.ShowCredits)
        {
            settings.ShowCredits = showCredits;
            reloadNeeded = true;
        }
        if (TryGetNumber(p, "syncOffsetMs", out var offset))
            settings.SyncOffsetMs = Math.Clamp((int)Math.Round(offset), LyricsSettings.MinSyncOffsetMs, LyricsSettings.MaxSyncOffsetMs);
        return reloadNeeded;
    }

    private void ApplySettingsToView(bool reloadNeeded)
    {
        OnUi(panel => panel.ApplySettings());
        if (reloadNeeded && isOpen)
        {
            loadedMediaKey = "";
            _ = LoadCurrentMediaAsync();
        }
    }

    private static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    double ILyricsPanelHost.PositionMs
    {
        get
        {
            lock (clock) return Math.Max(0, clock.PositionAt(Now) + settings.SyncOffsetMs);
        }
    }

    bool ILyricsPanelHost.IsPlaying
    {
        get
        {
            lock (clock) return clock.IsPlaying;
        }
    }

    (Action<bool> Listen, Func<double, double> Next) ILyricsPanelHost.Beat => beat;

    LyricsSettings ILyricsPanelHost.Settings => settings;

    // The clock goes there at once, so the line that was clicked lights up without waiting for the player.
    void ILyricsPanelHost.SeekTo(long lyricMs)
    {
        var position = Math.Max(0, lyricMs - settings.SyncOffsetMs);
        lock (clock) clock.Jump(position, Now);
        player?.Raise(PlayerSeek, LyricsJson.Element(new() { ["positionMs"] = position }));
    }

    void ILyricsPanelHost.ChangeSettings(Action<LyricsSettings> change)
    {
        change(settings);
        settings.Save();
        view?.ApplySettings();
    }

    void ILyricsPanelHost.SearchAgain()
    {
        loadedMediaKey = "";
        _ = LoadCurrentMediaAsync();
    }

    // The player opens its page for an artist, or searches for the name when it has none.
    void ILyricsPanelHost.ShowPerson(string name) =>
        _ = player?.Request("host.showPerson", LyricsJson.Element(new() { ["name"] = name }));

    void ILyricsPanelHost.ShowSettings() =>
        _ = player?.Request("player.openSettings", LyricsJson.Element(new() { ["page"] = "lyrics" }));

    void ILyricsPanelHost.TogglePin() => player?.Raise(PlayerToggleSidebarPin);

    void ILyricsPanelHost.Close() => player?.Raise(PlayerCloseSidebar);

    private void OnUi(Action<LyricsView> action) => ui?.TryEnqueue(() =>
    {
        if (view is { } panel) action(panel);
    });

    private void Show(LyricsState newState)
    {
        // The people behind a song join lyrics that already show, which then stay where they are.
        var onlyPeople = ReferenceEquals(newState.Sheet, state.Sheet) && !newState.People.IsEmpty;
        state = newState;
        OnUi(panel =>
        {
            if (onlyPeople) panel.AddPeople(newState);
            else panel.Show(newState);
        });
    }

    private async Task LoadCurrentMediaAsync()
    {
        if (currentMedia is not { ValueKind: JsonValueKind.Object } payload) return;
        var key = $"{ReadString(payload, "path")}\n{ReadString(payload, "title")}\n{ReadString(payload, "artist")}";
        if (key == loadedMediaKey) return;
        loadedMediaKey = key;
        await LoadAsync(payload);
    }

    private Task LoadAsync(JsonElement? payload) => loader!.LoadAsync(ReadSong(payload), settings, Show);

    private static Song ReadSong(JsonElement? payload, int seconds = 0) =>
        new(ReadString(payload, "path"), ReadString(payload, "title"), ReadString(payload, "artist"), ReadString(payload, "album"), seconds);

    // One service's lyrics: "lines", "syncedText" and who sent them in.
    private async Task<JsonElement?> FetchOnlineAsync(JsonElement? payload)
    {
        var provider = ReadString(payload, "provider");
        if (payload is not { } request || provider is not ("unison" or "lrcmux" or "lrclib")) return null;
        var seconds = TryGetNumber(request, "durationSeconds", out var duration) ? Math.Max(0, (int)duration) : 0;
        if (await core!.FindFromAsync(provider, ReadSong(payload, seconds)) is not { } found) return null;
        var credit = found.GetProperty("credit");
        return LyricsJson.Element(new()
        {
            ["lines"] = JsonArray.Create(found.GetProperty("lines")),
            ["syncedText"] = ReadString(found, "syncedText"),
            ["submitter"] = ReadString(credit, "submitter"),
            ["submitterKeyId"] = ReadString(credit, "submitterKeyId"),
            ["videoId"] = ReadString(credit, "videoId"),
        });
    }

    private JsonElement WriteSettings() => LyricsJson.Element(new()
    {
        ["internetFallback"] = settings.InternetFallback,
        ["internetUntimed"] = settings.InternetUntimed,
        ["unison"] = settings.Unison,
        ["lrcmux"] = settings.Lrcmux,
        ["lrclib"] = settings.Lrclib,
        ["embed"] = settings.Embed,
        ["fontFamily"] = settings.FontFamily,
        ["fontSize"] = settings.FontSize,
        ["fontWeight"] = settings.FontWeight,
        ["textAlignment"] = settings.TextAlignment,
        ["lineSpacing"] = settings.LineSpacing,
        ["wordSync"] = settings.WordSync,
        ["fadeInactiveLines"] = settings.FadeInactiveLines,
        ["showCredits"] = settings.ShowCredits,
        ["syncOffsetMs"] = settings.SyncOffsetMs,
    });

    private static bool TryGetBool(JsonElement payload, string name, out bool value)
    {
        if (payload.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
        {
            value = prop.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }

    private static bool TryGetString(JsonElement payload, string name, out string value)
    {
        if (payload.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? "";
            return true;
        }
        value = "";
        return false;
    }

    private static bool TryGetNumber(JsonElement payload, string name, out double value)
    {
        if (payload.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number)
        {
            value = prop.GetDouble();
            return true;
        }
        value = 0;
        return false;
    }

    private static string ReadString(JsonElement? payload, string name) =>
        payload is { } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
