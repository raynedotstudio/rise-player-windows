#include "RiseCoreClient.hpp"
#include "PlaybackTiming.hpp"
#include "PlayerThemePalette.hpp"
#include "ShellViewModel.hpp"
#include "PlayerViewModel.hpp"

#include <cassert>
#include <cstdint>
#include <iostream>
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

    // 3. Rust FFI: YouTube matching & normalization
    assert(ScoreYouTubeCandidate("Don't Start Now", 183'000, "Don't Start Now (Official Audio)", 184'000) == 99);
    assert(ScoreYouTubeCandidate("Don't Start Now", 183'000, "Don't Start Now (Remix)", 183'000) == INT32_MIN);
    assert(IsSameAlbum("Southpaw", "Southpaw (Deluxe Edition)"));

    const auto [cleanTitle, cleanArtist] = NormalizeYouTubeTrack("Daft Punk - One More Time (Official Video)", "Daft Punk - Topic");
    assert(cleanTitle == "One More Time");
    assert(cleanArtist == "Daft Punk");

    // 4. Rust FFI: PlaybackQueueClient
    PlaybackQueueClient queue;
    assert(queue.Replace({ "a.mp3", "b.mp3", "c.mp3" }, 1));
    assert(queue.Count() == 3);
    assert(queue.Index() == 1);
    assert(queue.StepNext(false, false));
    assert(queue.Index() == 2);
    assert(!queue.StepNext(false, false));
    assert(queue.StepNext(true, false));
    assert(queue.Index() == 0);

    // 5. Rust FFI: Dominant BGRA color
    const uint8_t pixels[16] = {
        255, 144, 30, 255,
        255, 144, 30, 255,
        255, 144, 30, 255,
        128, 128, 128, 255,
    };
    const auto dominant = ExtractDominantBgra(pixels, 2, 2);
    assert(dominant.has_value());
    assert(dominant->R == 30 && dominant->G == 144 && dominant->B == 255);

    // 6. Rust FFI: VideoAspectRules
    assert(ResolveVideoAspect(1920.0, 1080.0, 90.0, 1.0) == (1080.0 / 1920.0));

    // 7. Rust FFI: Apple Music & Spotify link parsers
    assert(IsAppleMusicUrl("https://MUSIC.APPLE.COM/us/album/x/1499378108"));
    assert(TryGetAppleMusicLookupId("https://music.apple.com/us/album/alone-again/1499378108?i=1499378115") == "1499378115");
    const auto spotify = TryParseSpotifyUrl("https://open.spotify.com/intl-de/album/6eUW0wxWtzkFdaEFsTJto6?si=abc");
    assert(spotify.has_value());
    assert(spotify->Kind == SpotifyLinkKind::Album);
    assert(spotify->Id == "6eUW0wxWtzkFdaEFsTJto6");

    // 8. C++20 MVVM ShellViewModel
    Rise::UI::ViewModels::ShellViewModel shellVm;
    assert(!shellVm.CanOpenSource());
    shellVm.SetStreamAddress("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT");
    assert(shellVm.CanOpenSource());

    // 9. Rust FFI: Playlist rendering
    const auto m3u = RenderPlaylist(PlaylistFormat::M3u8, { "C:\\Music\\a.mp3", "https://example.com/s.ogg" });
    assert(m3u.find("#EXTM3U") == 0);
    assert(m3u.find("C:\\Music\\a.mp3") != std::string::npos);

    // 10. Rust FFI: Streaming JSON/HTML + Settings + MpvEngineClient
    const auto appleJson = ParseAppleMusicTracksJson(R"({"results":[{"wrapperType":"track","trackName":"Test","artistName":"Artist","trackTimeMillis":1000}]})");
    assert(appleJson.find("Test") != std::string::npos);
    const auto spotifyJson = ParseSpotifyEmbedHtmlJson(R"(<script id="__NEXT_DATA__">{"props":{"pageProps":{"state":{"data":{"entity":{"type":"track","title":"Track1","subtitle":"Artist1"}}}}}}</script>)");
    assert(spotifyJson.find("Track1") != std::string::npos);
    MpvEngineClient missingMpv("nonexistent_libmpv.dll");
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

    // 12. Rust FFI: LRC lyrics + MediaDeviceClassifier
    const auto lrcJson = ParseLrcJson("[00:05.00]Hello Rise");
    assert(lrcJson.find("Hello Rise") != std::string::npos);
    const auto devKind = ClassifyMediaDevice("USB\\VID_05AC&PID_1290", "iPod", "Apple", "iPod", -1, false, true);
    assert(devKind.has_value() && *devKind == MediaDeviceKind::AppleDevice);
    assert(!ClassifyMediaDevice("STORAGE#Volume#123", "Local Disk", "", "").has_value());

    std::cout << "All rise_winui C++20 tests passed!\n";
    return 0;
}
