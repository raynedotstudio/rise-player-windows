#pragma once

#include "rise_core.h"

#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace Rise::Native
{
    struct MediaTags
    {
        std::string Title;
        std::string Artist;
        std::string Album;
        std::string Genre;
        uint32_t Year{};
        uint32_t TrackNumber{};
        uint64_t DurationMs{};
        std::optional<double> Rating;
        bool IsVideo{};
        std::vector<uint8_t> Artwork;
    };

    inline std::optional<MediaTags> ReadMediaTags(const std::string& pathUtf8, bool includeArtwork)
    {
        RiseMediaTags raw{};
        if (rise_read_tags(pathUtf8.c_str(), includeArtwork ? 1 : 0, &raw) == 0)
        {
            return std::nullopt;
        }

        struct Guard
        {
            RiseMediaTags* ptr;
            ~Guard() { rise_free_tags(ptr); }
        } guard{ &raw };

        MediaTags tags{};
        if (raw.title) tags.Title = raw.title;
        if (raw.artist) tags.Artist = raw.artist;
        if (raw.album) tags.Album = raw.album;
        if (raw.genre) tags.Genre = raw.genre;
        tags.Year = raw.year;
        tags.TrackNumber = raw.track_number;
        tags.DurationMs = raw.duration_ms;
        if (raw.has_rating != 0) tags.Rating = raw.rating;
        tags.IsVideo = raw.is_video != 0;
        if (raw.artwork_ptr && raw.artwork_len > 0)
        {
            tags.Artwork.assign(raw.artwork_ptr, raw.artwork_ptr + raw.artwork_len);
        }
        return tags;
    }

    inline bool IsSphericalVideoFile(const std::string& pathUtf8) noexcept
    {
        return !pathUtf8.empty() && rise_is_spherical_video_file(pathUtf8.c_str()) != 0;
    }

    inline int32_t ScoreYouTubeCandidate(
        const std::string& trackTitleUtf8,
        int64_t trackDurationMs,
        const std::string& candidateTitleUtf8,
        int64_t candidateDurationMs) noexcept
    {
        return rise_score_youtube_candidate(
            trackTitleUtf8.c_str(),
            trackDurationMs,
            candidateTitleUtf8.c_str(),
            candidateDurationMs);
    }

    inline bool IsSameAlbum(const std::string& appleAlbumUtf8, const std::string& youtubeAlbumUtf8) noexcept
    {
        return rise_is_same_album(appleAlbumUtf8.c_str(), youtubeAlbumUtf8.c_str()) != 0;
    }

    struct RgbColor
    {
        uint8_t R{};
        uint8_t G{};
        uint8_t B{};
    };

    inline std::optional<RgbColor> ExtractDominantBgra(
        const uint8_t* pixels,
        size_t width,
        size_t height) noexcept
    {
        RgbColor color{};
        if (rise_extract_dominant_bgra(pixels, width, height, &color.R, &color.G, &color.B) == 0)
        {
            return std::nullopt;
        }
        return color;
    }

    class LibraryDatabase final
    {
    public:
        explicit LibraryDatabase(const std::string& dbPathUtf8)
            : handle_(rise_library_open(dbPathUtf8.c_str()), &rise_library_close)
        {
        }

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }
        [[nodiscard]] RiseLibraryDb* Raw() const noexcept { return handle_.get(); }

    private:
        std::unique_ptr<RiseLibraryDb, decltype(&rise_library_close)> handle_;
    };

    inline std::pair<std::string, std::string> NormalizeYouTubeTrack(
        const std::string& titleUtf8,
        const std::string& authorUtf8)
    {
        char* cleanTitle = nullptr;
        char* cleanArtist = nullptr;
        rise_normalize_youtube_track(titleUtf8.c_str(), authorUtf8.c_str(), &cleanTitle, &cleanArtist);

        struct Guard
        {
            char* a;
            char* b;
            ~Guard()
            {
                rise_free_string(a);
                rise_free_string(b);
            }
        } guard{ cleanTitle, cleanArtist };

        return {
            cleanTitle ? std::string(cleanTitle) : std::string{},
            cleanArtist ? std::string(cleanArtist) : std::string{}
        };
    }

    class PlaybackQueueClient final
    {
    public:
        PlaybackQueueClient() noexcept
            : handle_(rise_queue_create(), &rise_queue_destroy)
        {
        }

        [[nodiscard]] size_t Count() const noexcept { return rise_queue_count(handle_.get()); }
        [[nodiscard]] size_t Index() const noexcept { return rise_queue_index(handle_.get()); }
        void SetIndex(size_t index) noexcept { rise_queue_set_index(handle_.get(), index); }

        bool Replace(const std::vector<std::string>& pathsUtf8, size_t index)
        {
            std::vector<const char*> ptrs;
            ptrs.reserve(pathsUtf8.size());
            for (const auto& p : pathsUtf8) ptrs.push_back(p.c_str());
            return rise_queue_replace(handle_.get(), ptrs.data(), ptrs.size(), index) != 0;
        }

        bool RemoveAt(size_t position) noexcept { return rise_queue_remove_at(handle_.get(), position) != 0; }
        void Move(size_t from, size_t to) noexcept { rise_queue_move(handle_.get(), from, to); }
        void Clear() noexcept { rise_queue_clear(handle_.get()); }
        bool StepNext(bool repeatAll, bool shuffling) noexcept { return rise_queue_step_next(handle_.get(), repeatAll ? 1 : 0, shuffling ? 1 : 0) != 0; }
        bool StepPrevious(bool repeatAll, bool shuffling) noexcept { return rise_queue_step_previous(handle_.get(), repeatAll ? 1 : 0, shuffling ? 1 : 0) != 0; }
        ptrdiff_t NextIndex(bool repeatAll, bool shuffling) const noexcept { return rise_queue_next_index(handle_.get(), repeatAll ? 1 : 0, shuffling ? 1 : 0); }

    private:
        std::unique_ptr<RisePlaybackQueue, decltype(&rise_queue_destroy)> handle_;
    };

    inline double ResolveVideoAspect(double width, double height, double rotation, double reportedAspect) noexcept
    {
        return rise_resolve_video_aspect(width, height, rotation, reportedAspect);
    }

    inline bool IsAppleMusicUrl(const std::string& urlUtf8) noexcept
    {
        return rise_is_apple_music_url(urlUtf8.c_str()) != 0;
    }

    inline std::optional<std::string> TryGetAppleMusicLookupId(const std::string& urlUtf8)
    {
        char* idPtr = nullptr;
        if (rise_apple_music_lookup_id(urlUtf8.c_str(), &idPtr) == 0 || !idPtr)
        {
            return std::nullopt;
        }
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ idPtr };
        return std::string(idPtr);
    }

    enum class SpotifyLinkKind : uint8_t
    {
        Track = 0,
        Album = 1,
        Artist = 2,
        Playlist = 3
    };

    struct SpotifyLink
    {
        SpotifyLinkKind Kind{};
        std::string Id;
    };

    inline std::optional<SpotifyLink> TryParseSpotifyUrl(const std::string& urlUtf8)
    {
        uint8_t kind = 0;
        char* idPtr = nullptr;
        if (rise_parse_spotify_url(urlUtf8.c_str(), &kind, &idPtr) == 0 || !idPtr)
        {
            return std::nullopt;
        }
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ idPtr };
        return SpotifyLink{ static_cast<SpotifyLinkKind>(kind), std::string(idPtr) };
    }

    enum class PlaylistFormat : uint8_t
    {
        M3u = 0,
        M3u8 = 1,
        Pls = 2,
        Xspf = 3
    };

    inline std::string RenderPlaylist(
        PlaylistFormat format,
        const std::vector<std::string>& entriesUtf8,
        const std::string& descriptionUtf8 = {})
    {
        std::vector<const char*> ptrs;
        ptrs.reserve(entriesUtf8.size());
        for (const auto& e : entriesUtf8) ptrs.push_back(e.c_str());

        char* outText = nullptr;
        const char* descPtr = descriptionUtf8.empty() ? nullptr : descriptionUtf8.c_str();
        if (rise_render_playlist(static_cast<uint8_t>(format), ptrs.data(), ptrs.size(), descPtr, &outText) == 0 || !outText)
        {
            return {};
        }
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ outText };
        return std::string(outText);
    }

    inline bool MpvIsEnabled(const std::string& valueUtf8) noexcept
    {
        return rise_mpv_is_enabled(valueUtf8.c_str()) != 0;
    }

    inline double MpvParsePositive(const std::string& valueUtf8) noexcept
    {
        return rise_mpv_parse_positive(valueUtf8.c_str());
    }

    inline std::optional<double> MpvTryParseFinite(const std::string& valueUtf8) noexcept
    {
        double v = 0.0;
        if (rise_mpv_try_parse_finite(valueUtf8.c_str(), &v) == 0) return std::nullopt;
        return v;
    }

    struct MpvEventData
    {
        int32_t EventId{};
        int32_t Error{};
    };

    class MpvEngineClient final
    {
    public:
        MpvEngineClient() noexcept = default;
        explicit MpvEngineClient(const std::string& libraryPathUtf8) noexcept
            : handle_(rise_mpv_open(libraryPathUtf8.c_str()), &rise_mpv_destroy)
        {
        }

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }

        bool Open(const std::string& libraryPathUtf8) noexcept
        {
            handle_.reset(rise_mpv_open(libraryPathUtf8.c_str()));
            return IsOpen();
        }

        void Close() noexcept { handle_.reset(); }

        int32_t Command(const std::vector<std::string>& args) const
        {
            if (!handle_ || args.empty()) return -1;
            std::vector<const char*> ptrs;
            ptrs.reserve(args.size());
            for (const auto& a : args) ptrs.push_back(a.c_str());
            return rise_mpv_command(handle_.get(), ptrs.data(), ptrs.size());
        }

        int32_t SetPropertyString(const std::string& nameUtf8, const std::string& valueUtf8) const noexcept
        {
            if (!handle_) return -1;
            return rise_mpv_set_property_string(handle_.get(), nameUtf8.c_str(), valueUtf8.c_str());
        }

        std::optional<std::string> GetPropertyString(const std::string& nameUtf8) const
        {
            if (!handle_) return std::nullopt;
            char* out = nullptr;
            if (rise_mpv_get_property_string(handle_.get(), nameUtf8.c_str(), &out) == 0 || !out)
            {
                return std::nullopt;
            }
            struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ out };
            return std::string(out);
        }

        std::optional<MpvEventData> WaitEvent(double timeoutSeconds) const noexcept
        {
            if (!handle_) return std::nullopt;
            MpvEventData ev{};
            if (rise_mpv_wait_event(handle_.get(), timeoutSeconds, &ev.EventId, &ev.Error) == 0)
            {
                return std::nullopt;
            }
            return ev;
        }

    private:
        std::unique_ptr<RiseMpvEngine, decltype(&rise_mpv_destroy)> handle_{ nullptr, &rise_mpv_destroy };
    };

    inline std::string ParseAppleMusicTracksJson(const std::string& jsonUtf8)
    {
        char* out = nullptr;
        if (rise_parse_apple_music_tracks_json(jsonUtf8.c_str(), &out) == 0 || !out) return {};
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ out };
        return std::string(out);
    }

    inline std::string ParseSpotifyEmbedHtmlJson(const std::string& htmlUtf8)
    {
        char* out = nullptr;
        if (rise_parse_spotify_embed_html_json(htmlUtf8.c_str(), &out) == 0 || !out) return {};
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ out };
        return std::string(out);
    }

    inline std::string LoadSettingsJson(const std::string& pathUtf8)
    {
        char* out = nullptr;
        if (rise_settings_load_json(pathUtf8.c_str(), &out) == 0 || !out) return {};
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ out };
        return std::string(out);
    }

    inline bool SaveSettingsJson(const std::string& pathUtf8, const std::string& jsonUtf8) noexcept
    {
        return rise_settings_save_json(pathUtf8.c_str(), jsonUtf8.c_str()) != 0;
    }

    struct LibraryItem
    {
        std::string Path;
        std::string Title;
        std::string Artist;
        std::string Album;
        std::string Genre;
        uint32_t Year{};
        uint32_t TrackNumber{};
        uint64_t DurationMs{};
        bool IsVideo{};
    };

    class LibraryDbClient final
    {
    public:
        LibraryDbClient() noexcept = default;
        explicit LibraryDbClient(const std::string& dbPathUtf8) noexcept
            : handle_(rise_library_open(dbPathUtf8.c_str()), &rise_library_close)
        {
        }

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }

        bool Open(const std::string& dbPathUtf8) noexcept
        {
            handle_.reset(rise_library_open(dbPathUtf8.c_str()));
            return IsOpen();
        }

        std::vector<LibraryItem> Query(const std::string& searchUtf8, size_t offset = 0, size_t limit = 100, size_t* outTotal = nullptr) const
        {
            std::vector<LibraryItem> result;
            if (!handle_) return result;

            RiseIndexedItem* rawItems = nullptr;
            size_t count = 0;
            size_t total = 0;
            const char* queryPtr = searchUtf8.empty() ? nullptr : searchUtf8.c_str();
            if (rise_library_query_items(handle_.get(), offset, limit, queryPtr, &rawItems, &count, &total) == 0)
            {
                return result;
            }
            if (outTotal) *outTotal = total;

            struct Guard
            {
                RiseIndexedItem* items;
                size_t count;
                ~Guard() { if (items) rise_library_free_items(items, count); }
            } guard{ rawItems, count };

            result.reserve(count);
            for (size_t i = 0; i < count; ++i)
            {
                const auto& r = rawItems[i];
                LibraryItem item;
                if (r.path) item.Path = r.path;
                if (r.title) item.Title = r.title;
                if (r.artist) item.Artist = r.artist;
                if (r.album) item.Album = r.album;
                if (r.genre) item.Genre = r.genre;
                item.Year = r.year;
                item.TrackNumber = r.track_number;
                item.DurationMs = r.duration_ms > 0 ? static_cast<uint64_t>(r.duration_ms) : 0ULL;
                if (r.extension)
                {
                    std::string_view ext(r.extension);
                    item.IsVideo = (ext == ".mp4" || ext == ".mkv" || ext == ".avi" || ext == ".mov" || ext == ".webm" || ext == ".wmv" || ext == ".m4v");
                }
                result.push_back(std::move(item));
            }
            return result;
        }

    private:
        std::unique_ptr<RiseLibraryDb, decltype(&rise_library_close)> handle_{ nullptr, &rise_library_close };
    };

    inline std::string ParseLrcJson(const std::string& contentUtf8)
    {
        char* out = nullptr;
        if (rise_parse_lrc_json(contentUtf8.c_str(), &out) == 0 || !out) return {};
        struct Guard { char* p; ~Guard() { rise_free_string(p); } } guard{ out };
        return std::string(out);
    }

    enum class MediaDeviceKind : uint8_t
    {
        MediaPlayer = 0,
        AppleDevice = 1,
        Zune = 2,
        Phone = 3,
        Camera = 4,
        AudioRecorder = 5
    };

    inline std::optional<MediaDeviceKind> ClassifyMediaDevice(
        const std::string& idUtf8,
        const std::string& nameUtf8,
        const std::string& manufacturerUtf8,
        const std::string& modelUtf8,
        int32_t wpdDeviceType = -1,
        bool isMassStorage = false,
        bool hasIpodControl = false) noexcept
    {
        uint8_t kind = 0;
        if (rise_classify_media_device(
                idUtf8.c_str(),
                nameUtf8.c_str(),
                manufacturerUtf8.c_str(),
                modelUtf8.c_str(),
                wpdDeviceType,
                isMassStorage ? 1 : 0,
                hasIpodControl ? 1 : 0,
                &kind) == 0)
        {
            return std::nullopt;
        }
        return static_cast<MediaDeviceKind>(kind);
    }
}
