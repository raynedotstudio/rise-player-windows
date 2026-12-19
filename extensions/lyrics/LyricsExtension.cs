using System;
using System.Collections.Generic;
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

        // Lets the player offer the lyrics sidebar before the view exists. The view is created lazily on first open.
        host.Handle(PlayerSidebarCapability, _ => Task.FromResult<JsonElement?>(null));

        // The host owns the settings controls and sends each change here, so the extension stays the single store.
        host.Handle("lyrics.settings.set", payload =>
        {
            if (payload is not { } p) return Task.FromResult<JsonElement?>(WriteSettings());
            if (p.TryGetProperty("internetFallback", out var a)) settings.InternetFallback = a.GetBoolean();
            if (p.TryGetProperty("internetUntimed", out var u)) settings.InternetUntimed = u.GetBoolean();
            if (p.TryGetProperty("unison", out var b)) settings.Unison = b.GetBoolean();
            if (p.TryGetProperty("lrcmux", out var m)) settings.Lrcmux = m.GetBoolean();
            if (p.TryGetProperty("lrclib", out var d)) settings.Lrclib = d.GetBoolean();
            if (p.TryGetProperty("embed", out var e)) settings.Embed = e.GetBoolean();
            if (p.TryGetProperty("fontFamily", out var f) && f.ValueKind == JsonValueKind.String) settings.FontFamily = f.GetString() ?? "";
            if (p.TryGetProperty("fontSize", out var s) && s.ValueKind == JsonValueKind.Number)
                settings.FontSize = Math.Clamp(s.GetDouble(), LyricsSettings.MinFontSize, LyricsSettings.MaxFontSize);
            settings.Save();
            ui?.TryEnqueue(() => view?.ApplyFont(settings.FontFamily, settings.FontSize));
            return Task.FromResult<JsonElement?>(WriteSettings());
        });

        // Runs off the UI thread, so the view is refreshed by the player when it next opens, not here.
        host.Handle("lyrics.settings.reset", _ =>
        {
            settings.ResetToDefaults();
            settings.Save();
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
                    });
                view.ApplyFont(settings.FontFamily, settings.FontSize);
                host.AttachView(PlayerSidebarPanel, view.Root);
                if (lastState is { } state) view.ApplyState(state);
                view.ApplyActive(activeIndex);
            }
            isOpen = open;
            view?.SetActive(open);
            if (open) _ = LoadCurrentMediaAsync();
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
            if (isOpen) UpdateActive(samplePosition);
        });

        host.Handle("lyrics.load", async payload =>
        {
            var state = await LoadAsync(payload);
            return JsonSerializer.SerializeToElement(new { plainText = loader.PlainText, lineCount = state.DisplayLines.Count }, Wire);
        });

        host.Handle("lyrics.plainText", payload => Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { text = loader.PlainText }, Wire)));

        // Single-provider lookup for other extensions (such as the metadata manager). Does not touch the panel or the loaded track.
        host.Handle("lyrics.fetchOnline", payload => FetchOnlineAsync(payload));

        host.Handle("lyrics.parse", payload =>
            Task.FromResult<JsonElement?>(WriteLines(LrcParser.Parse(ReadString(payload, "text")))));
    }

    private long CurrentPosition() =>
        samplePlaying ? samplePosition + sampleClock.ElapsedMilliseconds : samplePosition;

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
            Embed: settings.Embed);
        var state = await loader.LoadAsync(request);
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
            var plain = await OnlineLyrics.TryFetchPlainAsync(title, artist, album, duration);
            var referenceLines = plain?.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            var unison = await UnisonLyrics.TryFetchAsync(title, artist, album, referenceLines);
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
    }, Wire);

    private static JsonElement WriteLines(IReadOnlyList<LyricLine> lines) =>
        JsonSerializer.SerializeToElement(LyricsWire.ToDto(lines), Wire);

    private static string ReadString(JsonElement? payload, string name) =>
        payload is { } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
}
