#include "RiseCoreClient.hpp"
#include "PlaybackTiming.hpp"
#include "PlayerThemePalette.hpp"
#include "ShellViewModel.hpp"
#include "PlayerViewModel.hpp"
#include "NativeExtensionHost.hpp"

#include <cassert>
#include <cstdint>
#include <filesystem>
#include <iostream>
#include <mutex>
#include <string>
#include <vector>

int main()
{
    using namespace Rise::Native;

    // 1. PlaybackTiming
    assert(FormatTime(0) == "0:00");
    assert(FormatTime(65'000) == "1:05");
    assert(FormatTime(3'661'000) == "1:01:01");
    assert(VideoFitsArea(16.0 / 9.0, 1920.0, 1080.0));

    SeekScrubState scrub;
    assert(!scrub.IsScrubbing());
    scrub.Begin();
    assert(scrub.IsScrubbing());
    scrub.End();
    assert(!scrub.IsScrubbing());

    // 2. PlayerThemePalette
    constexpr auto ombre = GetOmbrePalette(false);
    static_assert(ombre.TopStart.Alpha == 0x99);
    constexpr auto vis = GetVisualiserPalette(true);
    static_assert(vis.TintOpacity == 0.50);

    // 3. The loaded core implements the ABI this shell was built against.
    EnsureCompatible();

    // 4. Rust core: play queue (state is a cached snapshot, refreshed after each change)
    PlaybackQueueClient queue(7);
    assert(queue.Replace({ "a.mp3", "b.mp3", "c.mp3" }, 1));
    assert(queue.Count() == 3);
    assert(queue.Index() == 1);
    assert(queue.StepNext(false, false));
    assert(queue.Index() == 2);
    assert(!queue.NextIndex(false, false).has_value());
    assert(!queue.StepNext(false, false));
    assert(queue.StepNext(true, false));
    assert(queue.Index() == 0);
    assert(queue.RemoveAt(0));
    assert(queue.Files().front() == "b.mp3");

    // 5. Errors carry the core's status and message
    bool threw = false;
    try { queue.SetIndex(99); }
    catch (const RiseError& error) { threw = error.Status() == RISE_STATUS_INVALID_ARGUMENT && std::string(error.what()).size() > 0; }
    assert(threw);
    assert(queue.Count() == 2);

    // 6. Rust core: media
    assert(DisplayAspect(1920.0, 1080.0, 90.0, 1.0) == (1080.0 / 1920.0));
    assert(!ReadMediaTags("definitely-missing.mp3", false).has_value());
    assert(!IsSphericalVideoFile("definitely-missing.mp4"));
    assert(NextRepeatMode(0, true) == 1);

    // 7. Rust core: streaming links
    const auto apple = ParseStreamingLink("https://music.apple.com/us/album/alone-again/1499378108?i=1499378115");
    assert(apple && apple->Service == "appleMusic" && apple->Id == "1499378115");
    const auto spotify = ParseStreamingLink("https://open.spotify.com/intl-de/album/6eUW0wxWtzkFdaEFsTJto6?si=abc");
    assert(spotify && spotify->Service == "spotify" && spotify->SpotifyKind == "album" && spotify->Id == "6eUW0wxWtzkFdaEFsTJto6");
    assert(!ParseStreamingLink("https://example.com/").has_value());

    // 8. C++20 MVVM ShellViewModel
    Rise::UI::ViewModels::ShellViewModel shellVm;
    assert(!shellVm.CanOpenSource());
    shellVm.SetStreamAddress("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT");
    assert(shellVm.CanOpenSource());

    // 9. Rust core: library index in a temporary folder
    {
        const auto dir = std::filesystem::temp_directory_path() / "rise-winui-tests";
        std::filesystem::remove_all(dir);
        LibraryDbClient library;
        assert(library.Open((dir / "index.db").string()));
        size_t total = 99;
        assert(library.Query("", 0, 10, &total).empty() && total == 0);

        // The hub catalog reads the same (empty) index.
        const auto catalog = library.OpenCatalog({ "C:\\hidden.mp3" });
        assert(catalog.Entries("albums", "title").empty());
        assert(catalog.Search("anything").empty());
        assert(catalog.Suggest("a").empty());
        bool threw = false;
        try { (void)catalog.Entries("podcasts"); }
        catch (const RiseError& error) { threw = error.Status() == RISE_STATUS_INVALID_ARGUMENT; }
        assert(threw);
    }

    // 10. Engine: a missing libmpv fails cleanly
    MpvEngineClient missingMpv;
    assert(!missingMpv.Open("nonexistent_libmpv.dll"));
    assert(!missingMpv.IsOpen());

    // 11. C++20 MVVM PlayerViewModel
    Rise::UI::ViewModels::PlayerViewModel playerVm;
    assert(!playerVm.HasMedia());
    playerVm.SetQueue({ "track1.mp3", "track2.mp3" }, 0);
    assert(playerVm.HasMedia());
    assert(playerVm.QueueCount() == 2);
    assert(playerVm.Title() == "track1");
    playerVm.SetVolume(0.5);
    assert(playerVm.Volume() == 0.5);

    // 12. Settings persistence round-trips
    {
        const auto dir = std::filesystem::temp_directory_path() / "rise-winui-settings";
        std::filesystem::remove_all(dir);
        {
            SettingsClient settings;
            assert(settings.Open((dir / "settings.json").string()));
            assert(settings.Opened() == RISE_SETTINGS_OPENED_NEW);
            assert(settings.GetInt("Player.Volume") == 100);
            settings.Set("Player.Volume", int64_t{ 250 });
            settings.Set("Player.Stream.Enabled", false);
            bool threw = false;
            try { settings.Set("Player.Volume", std::string("loud")); }
            catch (const RiseError& error) { threw = error.Status() == RISE_STATUS_INVALID_ARGUMENT; }
            assert(threw);
        }
        SettingsClient reopened;
        assert(reopened.Open((dir / "settings.json").string()));
        assert(reopened.GetInt("Player.Volume") == 100 && !reopened.GetBool("Player.Stream.Enabled"));
    }

    // 13. Session rules: track end, preload, resume and recently played
    {
        PlaybackQueueClient session(3);
        session.Replace({ "a.mp3", "b.mp3" }, 1);
        assert(session.TrackEndAction(0, false) == RISE_TRACK_END_STOP);
        assert(session.TrackEndAction(1, false) == RISE_TRACK_END_ADVANCE);
        assert(session.TrackEndAction(2, false) == RISE_TRACK_END_REPLAY_CURRENT);
        assert(!session.PreloadIndex(2, false).has_value());
        assert(session.PreloadIndex(1, false) == 0u);

        assert(ResumeUpdateFor(60'000, 600'000, std::nullopt) == RISE_RESUME_UPDATE_STORE);
        assert(ResumeUpdateFor(1'000, 600'000, 60'000) == RISE_RESUME_UPDATE_CLEAR);
        const auto start = ResumeStartFor(60'000, false, true);
        assert(start.Kind == RISE_RESUME_START_OFFER && start.PositionMs == 60'000);
        assert(ResumeStartFor(60'000, true, false).Kind == RISE_RESUME_START_FROM_START);

        auto stored = RecordRecent("", { "C:\\x\\song.mp3", "", "Artist", "", false });
        const auto recent = ParseRecent(stored);
        assert(recent.size() == 1 && recent[0].Title == "song" && recent[0].Artist == "Artist");
        assert(RemoveRecent(stored, "c:\\X\\SONG.MP3").empty());
    }

    // 14. Stream rules and the persistent match cache
    {
        assert(PlanStream("https://music.youtube.com/watch?v=abc") == RISE_STREAM_PLAN_PASSTHROUGH);
        assert(PlanStream("https://cdn.example/live.m3u8") == RISE_STREAM_PLAN_MANIFEST);
        assert(StreamResponseKind("text/html") == RISE_RESPONSE_KIND_HTML);
        assert(StreamHasDrm("#EXT-X-KEY:METHOD=SAMPLE-AES"));
        assert(ExtractStreamMediaUrl("<video src=\"a.mp4\">", "https://site.example/x/") == "https://site.example/x/a.mp4");
        assert(!ExtractStreamMediaUrl("<p>none</p>", "https://site.example/").has_value());
        assert(StreamUrlUsableUntil("https://cdn.example/a.mp3", 1000) == 1000 + 2 * 60 * 60);

        const auto dir = std::filesystem::temp_directory_path() / "rise-winui-matches";
        std::filesystem::remove_all(dir);
        const TrackRef track{ "Song", "Artist", "Album", 200 };
        {
            ResolutionCacheClient cache;
            assert(cache.Open((dir / "matches.json").string()));
            cache.Put(track, "dQw4w9WgXcQ", 100);
            bool threw = false;
            try { cache.Put(track, "nope", 100); }
            catch (const RiseError& error) { threw = error.Status() == RISE_STATUS_INVALID_ARGUMENT; }
            assert(threw);
        }
        ResolutionCacheClient reopened;
        assert(reopened.Open((dir / "matches.json").string()));
        assert(reopened.Get({ " SONG", "artist", "album", 200 }, 200) == "dQw4w9WgXcQ");
        reopened.Remove(track);
        assert(!reopened.Get(track, 200).has_value());
        std::filesystem::remove_all(dir);
    }

    // 15. A native extension (the Rust sample) driven through the C ABI from C++
    {
        std::vector<std::string> calls;
        std::mutex callsMutex;
        auto record = [&](std::string call) { std::lock_guard lock(callsMutex); calls.push_back(std::move(call)); };
        NativeExtensionHost::Callbacks callbacks;
        callbacks.Raise = [&](const std::string& name, const NativeExtensionHost::Payload&) { record("raise " + name); };
        callbacks.Subscribe = [&](const std::string& name) { record("subscribe " + name); };
        callbacks.Handle = [&](const std::string& name) { record("handle " + name); };
        callbacks.Request = [&](const std::string& name, const NativeExtensionHost::Payload& payload, uint64_t) { record("request " + name + " " + payload.value_or("")); };
        callbacks.AddMenuItem = [&](const std::string& item) { record("menu " + item); };

        wchar_t exePath[MAX_PATH]{};
        ::GetModuleFileNameW(nullptr, exePath, MAX_PATH);
        const auto samplePath = (std::filesystem::path(exePath).parent_path() / L"rise_extension_sample.dll").wstring();
        NativeExtensionHost extension;
        const bool loaded = extension.Load(samplePath, "C:\\data", callbacks);
        if (!loaded) std::cout << "native extension: " << extension.Error() << "\n";
        assert(loaded);
        assert(calls.size() == 5 && calls[0] == "handle stats.summary" && calls[2] == "subscribe player.currentMedia"
            && calls[4] == "raise stats.ready");

        extension.Publish("player.currentMedia", std::string(R"({"path":"a.flac","artist":"Bo"})"));
        extension.Publish("player.currentMedia", std::string(R"({"path":"b.flac","artist":"Bo"})"));
        NativeExtensionHost::Payload summary;
        extension.Invoke("stats.summary", std::nullopt, [&](NativeExtensionHost::Payload result) { summary = std::move(result); });
        assert(summary == std::string(R"({"topArtists":[{"name":"Bo","plays":2}],"tracks":2})"));

        bool answered = false;
        extension.Invoke("nobody.handles", std::nullopt, [&](NativeExtensionHost::Payload result) { answered = !result.has_value(); });
        assert(answered);

        NativeExtensionHost missing;
        assert(!missing.Load((std::filesystem::path(exePath).parent_path() / L"no_such_extension.dll").wstring(), "", {}) && !missing.Error().empty());
    }

    std::cout << "All rise_winui C++20 tests passed!\n";
    return 0;
}
