using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Rise.Player.Extensions;

[assembly: RiseExtension(typeof(Rise.Lyrics.LyricsExtension))]

namespace Rise.Lyrics;

// Lyrics requests the player can make. Each takes and returns JSON, so the player holds no lyrics types.
public sealed class LyricsExtension : IRiseExtension
{
    // Player events and slots this extension uses. They are the player's contract, not lyrics-specific names.
    private const string PlayerCurrentMedia = "player.currentMedia";
    private const string PlayerPosition = "player.position";
    private const string PlayerSidebarVisibility = "player.sidebarVisibility";
    private const string PlayerSidebarPanel = "player.sidebarPanel";
    private const string PlayerSidebarCapability = "player.sidebar";
    private const string PlayerCloseSidebar = "player.closeSidebar";
    private const string PlayerSeek = "player.seek";

    private LyricsView? view;
    private Microsoft.UI.Dispatching.DispatcherQueue? ui;
    private LyricsStateDto? lastState;
    private long samplePosition;
    private readonly System.Diagnostics.Stopwatch sampleClock = System.Diagnostics.Stopwatch.StartNew();
    private bool samplePlaying;
    private int activeIndex = -1;
    private readonly LyricsLoader loader = new();
    private LyricsSettings settings = new();
    private bool isOpen;
    private JsonElement? currentMedia;
    private string loadedMediaKey = "";

    public void Initialize(IExtensionHost host)
    {
        settings = LyricsSettings.Load(host.DataFolder);

        host.Handle("lyrics.settings.get", _ => Task.FromResult<JsonElement?>(WriteSettings()));

        host.Handle("lyrics.fonts.get", payload =>
        {
            var family = ReadString(payload, "family");
            if (string.IsNullOrEmpty(family) && payload is { } p && !p.TryGetProperty("family", out _))
                family = settings.FontFamily;
            var families = SystemFonts.GetFamilies();
            var weights = SystemFonts.GetWeights(family);
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { families, weights }, Wire));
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
                view = new LyricsView(
                    ms => host.Raise(PlayerSeek, JsonSerializer.SerializeToElement(new { positionMs = ms })),
                    CurrentPosition,
                    () =>
                    {
                        var index = loader.ActiveIndex(CurrentPosition());
                        if (index == activeIndex) return;
                        activeIndex = index;
                        view?.ApplyActive(index);
                    },
                    settings,
                    () => host.Raise(PlayerCloseSidebar));
                host.AttachView(PlayerSidebarPanel, view.Root);
                if (lastState is { } state) view.ApplyState(state);
                view.ApplyActive(activeIndex);
            }
            isOpen = open;
            view?.SetActive(open);
            if (open)
            {
                UpdateActive(CurrentPosition());
                _ = LoadCurrentMediaAsync();
            }
        });

        // Lyrics are only fetched while the panel is open, so a closed panel costs no file or network work.
        host.Subscribe(PlayerCurrentMedia, payload =>
        {
            currentMedia = payload;
            if (isOpen) _ = LoadCurrentMediaAsync();
        });

        // The player samples position every 500 ms. Between samples, CurrentPosition extrapolates from the sample time.
        host.Subscribe(PlayerPosition, payload =>
        {
            if (payload is not { } p || !p.TryGetProperty("positionMs", out var ms)) return;
            samplePosition = ms.GetInt64();
            sampleClock.Restart();
            samplePlaying = p.TryGetProperty("playing", out var playing) && playing.ValueKind == JsonValueKind.True;
            if (isOpen) UpdateActive(CurrentPosition());
        });

        host.Handle("lyrics.load", async payload =>
        {
            var state = await LoadAsync(payload);
            return JsonSerializer.SerializeToElement(new { plainText = loader.PlainText, lineCount = state.DisplayLines.Count }, Wire);
        });

        host.Handle("lyrics.plainText", _ => Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { text = loader.PlainText }, Wire)));

        // Single-provider lookup for other extensions (such as the metadata manager). Does not touch the panel or the loaded track.
        host.Handle("lyrics.fetchOnline", payload => FetchOnlineAsync(payload));

        host.Handle("lyrics.parse", payload =>
            Task.FromResult<JsonElement?>(WriteLines(LrcParser.Parse(ReadString(payload, "text")))));

        // Read-only local lyrics lookup for library search indexing (does not affect active playback state).
        host.Handle("lyrics.readLocal", async payload =>
        {
            var path = ReadString(payload, "path");
            if (string.IsNullOrWhiteSpace(path)) return null;
            var parsed = await Task.Run(() => LyricFileReader.Load(path)).ConfigureAwait(false);
            if (parsed.Count == 0) return null;
            var plain = string.Join(" ", parsed.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            return JsonSerializer.SerializeToElement(new { text = plain }, Wire);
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
        ui?.TryEnqueue(() =>
        {
            view?.ApplySettings(settings);
            UpdateActive(CurrentPosition());
        });
        if (reloadNeeded && isOpen)
        {
            loadedMediaKey = "";
            _ = LoadCurrentMediaAsync();
        }
    }

    private long CurrentPosition()
    {
        var raw = samplePlaying ? samplePosition + sampleClock.ElapsedMilliseconds : samplePosition;
        return Math.Max(0, raw + settings.SyncOffsetMs);
    }

    private void UpdateActive(long position)
    {
        var index = loader.ActiveIndex(position);
        if (index == activeIndex) return;
        activeIndex = index;
        ui?.TryEnqueue(() => view?.ApplyActive(index));
    }

    private async Task LoadCurrentMediaAsync()
    {
        if (currentMedia is not { ValueKind: JsonValueKind.Object } payload) return;
        var key = $"{ReadString(payload, "path")}\n{ReadString(payload, "title")}\n{ReadString(payload, "artist")}";
        if (key == loadedMediaKey) return;
        loadedMediaKey = key;
        await LoadAsync(payload);
    }

    private async Task<LyricsStateDto> LoadAsync(JsonElement? payload)
    {
        var request = new LoadRequest(
            Path: ReadString(payload, "path"),
            Title: ReadString(payload, "title"),
            Artist: ReadString(payload, "artist"),
            Album: ReadString(payload, "album"),
            InternetFallback: settings.InternetFallback,
            InternetUntimed: settings.InternetUntimed,
            Unison: settings.Unison,
            Lrcmux: settings.Lrcmux,
            Lrclib: settings.Lrclib,
            Embed: settings.Embed,
            ShowCredits: settings.ShowCredits);
        var state = await loader.LoadAsync(request, loadingState =>
        {
            lastState = loadingState;
            ui?.TryEnqueue(() => view?.ApplyState(loadingState));
        });
        lastState = state;
        activeIndex = loader.ActiveIndex(CurrentPosition());
        var index = activeIndex;
        ui?.TryEnqueue(() =>
        {
            view?.ApplyState(state);
            view?.ApplyActive(index);
        });
        return state;
    }

    private static async Task<JsonElement?> FetchOnlineAsync(JsonElement? payload)
    {
        var title = ReadString(payload, "title");
        var artist = ReadString(payload, "artist");
        var album = ReadString(payload, "album");
        var duration = payload is { } p && p.TryGetProperty("durationSeconds", out var d) && d.ValueKind == JsonValueKind.Number ? (int)d.GetDouble() : 0;
        var provider = ReadString(payload, "provider");

        if (provider == "lrcmux")
        {
            var lrcmux = await LrcmuxLyrics.TryFetchAsync(title, artist, album, duration);
            return lrcmux == null ? null : WriteOnline(lrcmux.Lines, lrcmux.SyncedText, "", "", "");
        }

        if (provider == "lrclib")
        {
            var online = await OnlineLyrics.TryFetchAsync(title, artist, album, duration);
            return online == null ? null : WriteOnline(online.Lines, online.SyncedText, "", "", "");
        }

        if (provider == "unison")
        {
            var unison = await UnisonLyrics.TryFetchAsync(
                title,
                artist,
                album,
                async ct =>
                {
                    var plain = await OnlineLyrics.TryFetchPlainAsync(title, artist, album, duration, ct);
                    return plain?.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
                });
            return unison == null ? null : WriteOnline(unison.Lines, "", unison.Submitter, unison.SubmitterKeyId, unison.VideoId);
        }

        return null;
    }

    private static JsonElement WriteOnline(IReadOnlyList<LyricLine> lines, string syncedText, string submitter, string submitterKeyId, string videoId) =>
        JsonSerializer.SerializeToElement(new
        {
            lines = LyricsWire.ToDto(lines),
            syncedText,
            submitter,
            submitterKeyId,
            videoId,
        }, Wire);

    private JsonElement WriteSettings() => JsonSerializer.SerializeToElement(new
    {
        internetFallback = settings.InternetFallback,
        internetUntimed = settings.InternetUntimed,
        unison = settings.Unison,
        lrcmux = settings.Lrcmux,
        lrclib = settings.Lrclib,
        embed = settings.Embed,
        fontFamily = settings.FontFamily,
        fontSize = settings.FontSize,
        fontWeight = settings.FontWeight,
        textAlignment = settings.TextAlignment,
        lineSpacing = settings.LineSpacing,
        wordSync = settings.WordSync,
        fadeInactiveLines = settings.FadeInactiveLines,
        showCredits = settings.ShowCredits,
        syncOffsetMs = settings.SyncOffsetMs,
    }, Wire);

    private static JsonElement WriteLines(IReadOnlyList<LyricLine> lines) =>
        JsonSerializer.SerializeToElement(LyricsWire.ToDto(lines), Wire);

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

    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
}
