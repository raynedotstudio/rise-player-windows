#pragma once

// C++ bindings for rise_core (native/rise-ffi/include/rise_core.h). Every call that can fail throws
// Rise::Native::RiseError carrying the status and the core's message; Rust-owned buffers are freed
// by RAII. Records arrive as JSON and are parsed with Windows.Data.Json, which this shell already uses.

#include "rise_core.h"

#include <winrt/Windows.Data.Json.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>

#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <memory>
#include <optional>
#include <random>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace Rise::Native
{
    // ---- ABI plumbing -------------------------------------------------------------------------

    class RiseError final : public std::runtime_error
    {
    public:
        RiseError(RiseStatus status, const std::string& message) : std::runtime_error(message), status_(status) {}
        [[nodiscard]] RiseStatus Status() const noexcept { return status_; }

    private:
        RiseStatus status_;
    };

    namespace Detail
    {
        // Owns a RiseBuffer and frees it exactly once.
        class Buffer final
        {
        public:
            Buffer() noexcept = default;
            Buffer(const Buffer&) = delete;
            Buffer& operator=(const Buffer&) = delete;
            ~Buffer() { rise_buffer_free(raw_); }

            RiseBuffer* Out() noexcept { return &raw_; }
            [[nodiscard]] std::string Text() const { return raw_.data ? std::string(reinterpret_cast<const char*>(raw_.data), raw_.len) : std::string{}; }
            [[nodiscard]] std::vector<uint8_t> Bytes() const { return raw_.data ? std::vector<uint8_t>(raw_.data, raw_.data + raw_.len) : std::vector<uint8_t>{}; }

        private:
            RiseBuffer raw_{};
        };

        inline std::string LastError(RiseStatus status)
        {
            Buffer message;
            if (rise_last_error_message(message.Out()) == RISE_STATUS_OK)
            {
                auto text = message.Text();
                if (!text.empty()) return text;
            }
            return "rise_core call failed with status " + std::to_string(static_cast<int>(status));
        }

        inline void Check(RiseStatus status)
        {
            if (status != RISE_STATUS_OK) throw RiseError(status, LastError(status));
        }

        inline std::string Escape(std::string_view text)
        {
            std::string out;
            out.reserve(text.size() + 2);
            out.push_back('"');
            for (const char c : text)
            {
                switch (c)
                {
                case '"': out += "\\\""; break;
                case '\\': out += "\\\\"; break;
                case '\n': out += "\\n"; break;
                case '\r': out += "\\r"; break;
                case '\t': out += "\\t"; break;
                default:
                    if (static_cast<unsigned char>(c) < 0x20)
                    {
                        char hex[8];
                        std::snprintf(hex, sizeof hex, "\\u%04x", static_cast<unsigned>(c));
                        out += hex;
                    }
                    else
                    {
                        out.push_back(c);
                    }
                }
            }
            out.push_back('"');
            return out;
        }

        inline std::string JsonArray(const std::vector<std::string>& items)
        {
            std::string out = "[";
            for (size_t i = 0; i < items.size(); ++i)
            {
                if (i) out.push_back(',');
                out += Escape(items[i]);
            }
            out.push_back(']');
            return out;
        }

        inline winrt::Windows::Data::Json::JsonValue ParseJson(const std::string& text)
        {
            return winrt::Windows::Data::Json::JsonValue::Parse(winrt::to_hstring(text));
        }

        inline std::string String(const winrt::Windows::Data::Json::JsonObject& obj, std::wstring_view key)
        {
            const auto value = obj.TryLookup(key);
            return value && value.ValueType() == winrt::Windows::Data::Json::JsonValueType::String
                ? winrt::to_string(value.GetString())
                : std::string{};
        }

        inline double Number(const winrt::Windows::Data::Json::JsonObject& obj, std::wstring_view key)
        {
            const auto value = obj.TryLookup(key);
            return value && value.ValueType() == winrt::Windows::Data::Json::JsonValueType::Number ? value.GetNumber() : 0.0;
        }

        inline bool Boolean(const winrt::Windows::Data::Json::JsonObject& obj, std::wstring_view key)
        {
            const auto value = obj.TryLookup(key);
            return value && value.ValueType() == winrt::Windows::Data::Json::JsonValueType::Boolean && value.GetBoolean();
        }
    }

    // Throws when the loaded rise_core does not implement the ABI this shell was built against.
    inline void EnsureCompatible()
    {
        if (rise_abi_version() != RISE_ABI_VERSION)
        {
            throw std::runtime_error("rise_core.dll implements ABI " + std::to_string(rise_abi_version()) +
                ", this shell expects " + std::to_string(RISE_ABI_VERSION) + ". Rebuild native/ with cargo.");
        }
    }

    // ---- Media --------------------------------------------------------------------------------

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

    // The file's tags, or nullopt when it is missing, unsupported or has none.
    inline std::optional<MediaTags> ReadMediaTags(const std::string& pathUtf8, bool includeArtwork)
    {
        Detail::Buffer json, artwork;
        const auto status = rise_media_read_tags(pathUtf8.c_str(), includeArtwork, json.Out(), artwork.Out());
        if (status == RISE_STATUS_NOT_FOUND || status == RISE_STATUS_UNSUPPORTED || status == RISE_STATUS_METADATA || status == RISE_STATUS_IO)
            return std::nullopt;
        Detail::Check(status);

        const auto obj = Detail::ParseJson(json.Text()).GetObject();
        MediaTags tags;
        tags.Title = Detail::String(obj, L"title");
        tags.Artist = Detail::String(obj, L"artist");
        tags.Album = Detail::String(obj, L"album");
        tags.Genre = Detail::String(obj, L"genre");
        tags.Year = static_cast<uint32_t>(Detail::Number(obj, L"year"));
        tags.TrackNumber = static_cast<uint32_t>(Detail::Number(obj, L"trackNumber"));
        tags.DurationMs = static_cast<uint64_t>(Detail::Number(obj, L"durationMs"));
        if (const auto rating = obj.TryLookup(L"rating"); rating && rating.ValueType() == winrt::Windows::Data::Json::JsonValueType::Number)
            tags.Rating = rating.GetNumber();
        tags.IsVideo = Detail::Boolean(obj, L"isVideo");
        tags.Artwork = artwork.Bytes();
        return tags;
    }

    inline bool IsSphericalVideoFile(const std::string& pathUtf8) noexcept
    {
        bool spherical = false;
        return !pathUtf8.empty() && rise_media_is_spherical_file(pathUtf8.c_str(), &spherical) == RISE_STATUS_OK && spherical;
    }

    inline double DisplayAspect(double width, double height, double rotation, double reportedAspect) noexcept
    {
        return rise_media_display_aspect(width, height, rotation, reportedAspect);
    }

    // ---- Streaming ----------------------------------------------------------------------------

    struct StreamingLink
    {
        std::string Service;    // "appleMusic" or "spotify"
        std::string Id;         // iTunes lookup id or Spotify id (may be empty for Apple Music)
        std::string SpotifyKind; // "track", "album", "artist" or "playlist"
    };

    // Recognises an Apple Music or Spotify link, or returns nullopt.
    inline std::optional<StreamingLink> ParseStreamingLink(const std::string& urlUtf8)
    {
        if (urlUtf8.empty()) return std::nullopt;
        Detail::Buffer json;
        Detail::Check(rise_streaming_parse_link(urlUtf8.c_str(), json.Out()));
        const auto value = Detail::ParseJson(json.Text());
        if (value.ValueType() != winrt::Windows::Data::Json::JsonValueType::Object) return std::nullopt;
        const auto obj = value.GetObject();
        return StreamingLink{
            Detail::String(obj, L"service"),
            Detail::String(obj, obj.HasKey(L"lookupId") ? L"lookupId" : L"id"),
            Detail::String(obj, L"kind"),
        };
    }

    // ---- Stream URLs ---------------------------------------------------------------------------

    // The catalogue fields that identify a track for the match cache.
    struct TrackRef
    {
        std::string Title;
        std::string Artist;
        std::string Album;
        int64_t DurationSeconds = 0;
    };

    // The caller does the HTTP requests; these say what each URL needs and read the responses.

    inline RiseStreamPlan PlanStream(const std::string& urlUtf8)
    {
        RiseStreamPlan plan = RISE_STREAM_PLAN_PASSTHROUGH;
        Detail::Check(rise_stream_plan(urlUtf8.c_str(), &plan));
        return plan;
    }

    inline RiseResponseKind StreamResponseKind(const std::string& mediaType)
    {
        RiseResponseKind kind = RISE_RESPONSE_KIND_MEDIA;
        Detail::Check(rise_stream_response_kind(mediaType.c_str(), &kind));
        return kind;
    }

    inline bool StreamHasDrm(const std::string& manifest)
    {
        bool drm = false;
        Detail::Check(rise_stream_has_drm(manifest.c_str(), &drm));
        return drm;
    }

    // The best media URL in a web page, resolved against baseUrl; nullopt when there is none.
    inline std::optional<std::string> ExtractStreamMediaUrl(const std::string& html, const std::string& baseUrl)
    {
        Detail::Buffer url;
        Detail::Check(rise_stream_extract_media_url(html.c_str(), baseUrl.c_str(), url.Out()));
        auto text = url.Text();
        return text.empty() ? std::nullopt : std::optional<std::string>(std::move(text));
    }

    // Until when (Unix seconds) a signed stream URL can be reused.
    inline int64_t StreamUrlUsableUntil(const std::string& url, int64_t nowUnixSeconds)
    {
        int64_t until = 0;
        Detail::Check(rise_stream_url_usable_until(url.c_str(), nowUnixSeconds, &until));
        return until;
    }

    // The persistent track-to-YouTube-video match cache, so a replayed track skips its search.
    class ResolutionCacheClient final
    {
    public:
        // Opens (creating its folder if needed) the file. Returns false, leaving the client closed, on failure.
        bool Open(const std::string& pathUtf8) noexcept
        {
            RiseResolutionCache* cache = nullptr;
            if (rise_resolution_cache_open(pathUtf8.c_str(), &cache) != RISE_STATUS_OK) return false;
            handle_.reset(cache);
            return true;
        }

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }

        [[nodiscard]] std::optional<std::string> Get(const TrackRef& track, int64_t nowUnixSeconds) const
        {
            Detail::Buffer id;
            Detail::Check(rise_resolution_cache_get(handle_.get(), track.Title.c_str(), track.Artist.c_str(),
                track.Album.c_str(), track.DurationSeconds, nowUnixSeconds, id.Out()));
            auto text = id.Text();
            return text.empty() ? std::nullopt : std::optional<std::string>(std::move(text));
        }

        // Throws RiseError (InvalidArgument) for a malformed video id.
        void Put(const TrackRef& track, const std::string& videoId, int64_t nowUnixSeconds) const
        {
            Detail::Check(rise_resolution_cache_put(handle_.get(), track.Title.c_str(), track.Artist.c_str(),
                track.Album.c_str(), track.DurationSeconds, videoId.c_str(), nowUnixSeconds));
        }

        void Remove(const TrackRef& track) const
        {
            Detail::Check(rise_resolution_cache_remove(handle_.get(), track.Title.c_str(), track.Artist.c_str(),
                track.Album.c_str(), track.DurationSeconds));
        }

    private:
        std::unique_ptr<RiseResolutionCache, decltype(&rise_resolution_cache_close)> handle_{ nullptr, &rise_resolution_cache_close };
    };

    // ---- Playback rules -----------------------------------------------------------------------

    // 0 = off, 1 = all, 2 = one.
    inline uint8_t NextRepeatMode(uint8_t current, bool queueHasMultiple)
    {
        uint8_t next = 0;
        Detail::Check(rise_repeat_mode_next(current, queueHasMultiple, &next));
        return next;
    }

    // ---- Session rules: resume positions and recently played ----------------------------------

    inline RiseResumeUpdate ResumeUpdateFor(int64_t positionMs, int64_t durationMs, std::optional<int64_t> storedMs)
    {
        RiseResumeUpdate update = RISE_RESUME_UPDATE_KEEP;
        Detail::Check(rise_resume_update(positionMs, durationMs, storedMs.has_value(), storedMs.value_or(0), &update));
        return update;
    }

    struct ResumeStart
    {
        RiseResumeStart Kind = RISE_RESUME_START_FROM_START;
        int64_t PositionMs = 0;
    };

    // resumable is false for streams and discs, which never resume.
    inline ResumeStart ResumeStartFor(std::optional<int64_t> storedMs, bool autoResume, bool resumable)
    {
        ResumeStart start;
        Detail::Check(rise_resume_start(storedMs.has_value(), storedMs.value_or(0), autoResume, resumable, &start.Kind, &start.PositionMs));
        return start;
    }

    struct RecentItem
    {
        std::string Path, Title, Artist, Album;
        bool IsVideo = false;
    };

    // The recently played list's stored form is an opaque string; these return the new stored form.
    inline std::string RecordRecent(const std::string& stored, const RecentItem& item)
    {
        const std::string json = "{\"path\":" + Detail::Escape(item.Path) + ",\"title\":" + Detail::Escape(item.Title)
            + ",\"artist\":" + Detail::Escape(item.Artist) + ",\"album\":" + Detail::Escape(item.Album)
            + ",\"isVideo\":" + (item.IsVideo ? "true" : "false") + "}";
        Detail::Buffer updated;
        Detail::Check(rise_recent_record(stored.c_str(), json.c_str(), updated.Out()));
        return updated.Text();
    }

    inline std::string RemoveRecent(const std::string& stored, const std::string& path)
    {
        Detail::Buffer updated;
        Detail::Check(rise_recent_remove(stored.c_str(), path.c_str(), updated.Out()));
        return updated.Text();
    }

    inline std::vector<RecentItem> ParseRecent(const std::string& stored)
    {
        Detail::Buffer json;
        Detail::Check(rise_recent_parse(stored.c_str(), json.Out()));
        std::vector<RecentItem> items;
        for (const auto& value : Detail::ParseJson(json.Text()).GetArray())
        {
            const auto obj = value.GetObject();
            items.push_back({ Detail::String(obj, L"path"), Detail::String(obj, L"title"), Detail::String(obj, L"artist"),
                Detail::String(obj, L"album"), Detail::Boolean(obj, L"isVideo") });
        }
        return items;
    }

    // The play queue. State reads come from a snapshot refreshed after every change, so they are cheap.
    class PlaybackQueueClient final
    {
    public:
        explicit PlaybackQueueClient(uint64_t seed = std::random_device{}())
            : handle_(Create(seed), &rise_queue_destroy)
        {
            Refresh();
        }

        [[nodiscard]] size_t Count() const noexcept { return files_.size(); }
        [[nodiscard]] size_t Index() const noexcept { return index_; }
        [[nodiscard]] const std::vector<std::string>& Files() const noexcept { return files_; }

        void SetIndex(size_t index) { Update(rise_queue_set_index(handle_.get(), index)); }

        bool Replace(const std::vector<std::string>& pathsUtf8, size_t index)
        {
            bool changed = false;
            Update(rise_queue_replace(handle_.get(), Detail::JsonArray(pathsUtf8).c_str(), index, &changed));
            return changed;
        }

        void Append(const std::vector<std::string>& pathsUtf8) { Update(rise_queue_append(handle_.get(), Detail::JsonArray(pathsUtf8).c_str())); }

        // True when the removed track was current, so the caller must load the new current track.
        bool RemoveAt(size_t position)
        {
            bool wasCurrent = false;
            Update(rise_queue_remove_at(handle_.get(), position, &wasCurrent));
            return wasCurrent;
        }

        void Move(size_t from, size_t to) { Update(rise_queue_move(handle_.get(), from, to)); }
        void Clear() { Update(rise_queue_clear(handle_.get())); }

        bool StepNext(bool repeatAll, bool shuffling)
        {
            bool moved = false;
            Update(rise_queue_step_next(handle_.get(), repeatAll, shuffling, &moved));
            return moved;
        }

        bool StepPrevious(bool repeatAll, bool shuffling)
        {
            bool moved = false;
            Update(rise_queue_step_previous(handle_.get(), repeatAll, shuffling, &moved));
            return moved;
        }

        // The index that would play next, or nullopt when playback would stop.
        [[nodiscard]] std::optional<size_t> NextIndex(bool repeatAll, bool shuffling) const
        {
            bool has = false;
            size_t index = 0;
            Detail::Check(rise_queue_next_index(handle_.get(), repeatAll, shuffling, &has, &index));
            return has ? std::optional<size_t>(index) : std::nullopt;
        }

        // What follows a track that finished on its own. repeat: 0 = off, 1 = all, 2 = one.
        [[nodiscard]] RiseTrackEnd TrackEndAction(uint8_t repeat, bool shuffling) const
        {
            RiseTrackEnd action = RISE_TRACK_END_STOP;
            Detail::Check(rise_queue_track_end_action(handle_.get(), repeat, shuffling, &action));
            return action;
        }

        // The track to preload for a gapless change, or nullopt while the current track repeats.
        [[nodiscard]] std::optional<size_t> PreloadIndex(uint8_t repeat, bool shuffling) const
        {
            bool has = false;
            size_t index = 0;
            Detail::Check(rise_queue_preload_index(handle_.get(), repeat, shuffling, &has, &index));
            return has ? std::optional<size_t>(index) : std::nullopt;
        }

    private:
        static RiseQueue* Create(uint64_t seed)
        {
            RiseQueue* queue = nullptr;
            Detail::Check(rise_queue_create(seed, &queue));
            return queue;
        }

        // Applies a mutation's status, then refreshes the snapshot (also after a failure, which changes nothing).
        void Update(RiseStatus status)
        {
            Refresh();
            Detail::Check(status);
        }

        void Refresh()
        {
            Detail::Buffer json;
            Detail::Check(rise_queue_snapshot(handle_.get(), hasRevision_ ? revision_ : UINT64_MAX, json.Out()));
            const auto obj = Detail::ParseJson(json.Text()).GetObject();
            revision_ = static_cast<uint64_t>(Detail::Number(obj, L"revision"));
            hasRevision_ = true;
            index_ = static_cast<size_t>(Detail::Number(obj, L"index"));
            if (const auto files = obj.TryLookup(L"files"); files && files.ValueType() == winrt::Windows::Data::Json::JsonValueType::Array)
            {
                files_.clear();
                for (const auto& file : files.GetArray()) files_.push_back(winrt::to_string(file.GetString()));
            }
        }

        std::unique_ptr<RiseQueue, decltype(&rise_queue_destroy)> handle_;
        std::vector<std::string> files_;
        size_t index_{};
        uint64_t revision_{};
        bool hasRevision_{};
    };

    // ---- Library ------------------------------------------------------------------------------

    struct LibraryItem
    {
        std::string Path;
        std::string Name;
        std::string Extension;
        std::string Title;
        std::string Artist;
        std::string Album;
        std::string Genre;
        uint32_t Year{};
        uint32_t TrackNumber{};
        uint64_t DurationMs{};
        bool IsVideo{};
    };

    class HubCatalogClient;

    class LibraryDbClient final
    {
    public:
        LibraryDbClient() noexcept = default;

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }

        // Opens (creating if needed) the index. Returns false, leaving the client closed, on failure.
        bool Open(const std::string& dbPathUtf8) noexcept
        {
            RiseLibrary* library = nullptr;
            if (rise_library_open(dbPathUtf8.c_str(), &library) != RISE_STATUS_OK) return false;
            handle_.reset(library);
            return true;
        }

        // Items ordered by name; `limit` 0 means all. A non-empty search filters by name, title, album or artist.
        std::vector<LibraryItem> Query(const std::string& searchUtf8, size_t offset = 0, size_t limit = 100, size_t* outTotal = nullptr) const
        {
            if (!handle_) return {};
            Detail::Buffer json;
            Detail::Check(rise_library_query(handle_.get(), offset, limit, searchUtf8.empty() ? nullptr : searchUtf8.c_str(), json.Out()));

            const auto page = Detail::ParseJson(json.Text()).GetObject();
            if (outTotal) *outTotal = static_cast<size_t>(Detail::Number(page, L"total"));

            std::vector<LibraryItem> result;
            for (const auto& value : page.GetNamedArray(L"items"))
            {
                const auto obj = value.GetObject();
                LibraryItem item;
                item.Path = Detail::String(obj, L"path");
                item.Name = Detail::String(obj, L"name");
                item.Extension = Detail::String(obj, L"extension");
                item.Title = Detail::String(obj, L"title");
                item.Artist = Detail::String(obj, L"artist");
                item.Album = Detail::String(obj, L"album");
                item.Genre = Detail::String(obj, L"genre");
                item.Year = static_cast<uint32_t>(Detail::Number(obj, L"year"));
                item.TrackNumber = static_cast<uint32_t>(Detail::Number(obj, L"trackNumber"));
                item.DurationMs = static_cast<uint64_t>(Detail::Number(obj, L"durationMs"));
                item.IsVideo = Detail::Boolean(obj, L"isVideo");
                result.push_back(std::move(item));
            }
            return result;
        }

        // Builds the browsable library (sections and search) from the index, leaving out hiddenPathsUtf8.
        // Build a new one after the library or the hidden list changes.
        [[nodiscard]] HubCatalogClient OpenCatalog(const std::vector<std::string>& hiddenPathsUtf8) const;

    private:
        std::unique_ptr<RiseLibrary, decltype(&rise_library_close)> handle_{ nullptr, &rise_library_close };
    };

    // One row on a library page: a single file for songs and videos, a group of files for albums and artists.
    struct HubEntry
    {
        std::string Title, Album, Artist, Genre, FileName;
        uint32_t Year = 0;
        uint32_t TrackNumber = 0;
        size_t TrackCount = 0;
        int64_t CreatedMs = 0, ModifiedMs = 0, DurationMs = 0;
        std::optional<double> Rating;
        std::vector<std::string> Paths;
        bool IsVideo = false;
    };

    // Matches in one section, as positions into that section's unsorted Entries().
    struct HubSearchSection
    {
        std::string Kind;
        std::vector<size_t> Entries;
    };

    struct HubSuggestion
    {
        std::string Text, Kind;
    };

    // The library as its pages see it. Kinds are "songs", "albums", "artists", "videos"; filters add "all";
    // sort fields are "title", "album", "artist", "genre", "trackCount", "year", "created", "modified", "length".
    class HubCatalogClient final
    {
    public:
        explicit HubCatalogClient(RiseHubCatalog* catalog) noexcept : handle_(catalog, &rise_hub_catalog_close) {}

        // A section's entries; an empty sort keeps index order, which search positions refer to.
        [[nodiscard]] std::vector<HubEntry> Entries(const std::string& kind, const std::string& sort = {}, bool descending = false) const
        {
            std::string request = "{\"kind\":" + Detail::Escape(kind) + ",\"descending\":" + (descending ? "true" : "false");
            if (!sort.empty()) request += ",\"sort\":" + Detail::Escape(sort);
            request += "}";
            Detail::Buffer json;
            Detail::Check(rise_hub_catalog_entries(handle_.get(), request.c_str(), json.Out()));
            std::vector<HubEntry> entries;
            for (const auto& value : Detail::ParseJson(json.Text()).GetArray())
                entries.push_back(ParseEntry(value.GetObject()));
            return entries;
        }

        [[nodiscard]] std::vector<HubSearchSection> Search(const std::string& query, const std::string& filter = "all",
            const std::string& sort = "title", bool descending = false) const
        {
            const std::string request = "{\"query\":" + Detail::Escape(query) + ",\"filter\":" + Detail::Escape(filter)
                + ",\"sort\":" + Detail::Escape(sort) + ",\"descending\":" + (descending ? "true" : "false") + "}";
            Detail::Buffer json;
            Detail::Check(rise_hub_catalog_search(handle_.get(), request.c_str(), json.Out()));
            std::vector<HubSearchSection> sections;
            for (const auto& value : Detail::ParseJson(json.Text()).GetArray())
            {
                const auto obj = value.GetObject();
                HubSearchSection section{ Detail::String(obj, L"kind"), {} };
                for (const auto& position : obj.GetNamedArray(L"entries"))
                    section.Entries.push_back(static_cast<size_t>(position.GetNumber()));
                sections.push_back(std::move(section));
            }
            return sections;
        }

        [[nodiscard]] std::vector<HubSuggestion> Suggest(const std::string& query) const
        {
            Detail::Buffer json;
            Detail::Check(rise_hub_catalog_suggest(handle_.get(), query.c_str(), json.Out()));
            std::vector<HubSuggestion> suggestions;
            for (const auto& value : Detail::ParseJson(json.Text()).GetArray())
            {
                const auto obj = value.GetObject();
                suggestions.push_back({ Detail::String(obj, L"text"), Detail::String(obj, L"kind") });
            }
            return suggestions;
        }

        void SetLyrics(const std::string& path, const std::string& text) const
        {
            Detail::Check(rise_hub_catalog_set_lyrics(handle_.get(), path.c_str(), text.c_str()));
        }

    private:
        static HubEntry ParseEntry(const winrt::Windows::Data::Json::JsonObject& obj)
        {
            HubEntry entry;
            entry.Title = Detail::String(obj, L"title");
            entry.Album = Detail::String(obj, L"album");
            entry.Artist = Detail::String(obj, L"artist");
            entry.Genre = Detail::String(obj, L"genre");
            entry.FileName = Detail::String(obj, L"fileName");
            entry.Year = static_cast<uint32_t>(Detail::Number(obj, L"year"));
            entry.TrackNumber = static_cast<uint32_t>(Detail::Number(obj, L"trackNumber"));
            entry.TrackCount = static_cast<size_t>(Detail::Number(obj, L"trackCount"));
            entry.CreatedMs = static_cast<int64_t>(Detail::Number(obj, L"createdMs"));
            entry.ModifiedMs = static_cast<int64_t>(Detail::Number(obj, L"modifiedMs"));
            entry.DurationMs = static_cast<int64_t>(Detail::Number(obj, L"durationMs"));
            if (obj.HasKey(L"rating")) entry.Rating = Detail::Number(obj, L"rating");
            for (const auto& path : obj.GetNamedArray(L"paths")) entry.Paths.push_back(winrt::to_string(path.GetString()));
            entry.IsVideo = Detail::Boolean(obj, L"isVideo");
            return entry;
        }

        std::unique_ptr<RiseHubCatalog, decltype(&rise_hub_catalog_close)> handle_;
    };

    inline HubCatalogClient LibraryDbClient::OpenCatalog(const std::vector<std::string>& hiddenPathsUtf8) const
    {
        if (!handle_) throw RiseError(RISE_STATUS_INVALID_ARGUMENT, "The library is not open.");
        RiseHubCatalog* catalog = nullptr;
        Detail::Check(rise_hub_catalog_open(handle_.get(), Detail::JsonArray(hiddenPathsUtf8).c_str(), &catalog));
        return HubCatalogClient(catalog);
    }

    // ---- Engine (libmpv via the core) ---------------------------------------------------------

    class MpvEngineClient final
    {
    public:
        MpvEngineClient() noexcept = default;

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }

        // Loads libmpv and starts a player with options that must be set before it initialises.
        // Returns false when libmpv cannot be loaded.
        bool Open(const std::string& libraryPathUtf8, const std::vector<std::pair<std::string, std::string>>& options = {}) noexcept
        {
            std::string json = "{";
            for (size_t i = 0; i < options.size(); ++i)
            {
                if (i) json.push_back(',');
                json += Detail::Escape(options[i].first) + ":" + Detail::Escape(options[i].second);
            }
            json.push_back('}');

            RiseEngine* engine = nullptr;
            if (rise_engine_open(libraryPathUtf8.c_str(), json.c_str(), &engine) != RISE_STATUS_OK) return false;
            handle_.reset(engine);
            return true;
        }

        void Close() noexcept { handle_.reset(); }

        // Runs an mpv command. Returns false when the engine is closed or mpv rejects it.
        bool Command(const std::vector<std::string>& args) const noexcept
        {
            return handle_ && rise_engine_command(handle_.get(), Detail::JsonArray(args).c_str()) == RISE_STATUS_OK;
        }

        bool SetPropertyString(const std::string& nameUtf8, const std::string& valueUtf8) const noexcept
        {
            return handle_ && rise_engine_set_property(handle_.get(), nameUtf8.c_str(), valueUtf8.c_str()) == RISE_STATUS_OK;
        }

        // The property's value, or nullopt while it is unavailable.
        std::optional<std::string> GetPropertyString(const std::string& nameUtf8) const
        {
            if (!handle_) return std::nullopt;
            Detail::Buffer value;
            const auto status = rise_engine_get_property(handle_.get(), nameUtf8.c_str(), value.Out());
            if (status == RISE_STATUS_NOT_FOUND || status == RISE_STATUS_ENGINE) return std::nullopt;
            Detail::Check(status);
            return value.Text();
        }

    private:
        std::unique_ptr<RiseEngine, decltype(&rise_engine_close)> handle_{ nullptr, &rise_engine_close };
    };

    // ---- Settings ------------------------------------------------------------------------------

    // The settings file. The core holds every known key's default and rules, so reads need no fallback and
    // writes are clamped or refused there. Keys match the other shells, so they read the same file format.
    class SettingsClient final
    {
    public:
        SettingsClient() noexcept = default;

        // Opens (creating if needed) the file. Returns false, leaving the client closed, on failure.
        bool Open(const std::string& pathUtf8) noexcept
        {
            RiseSettings* settings = nullptr;
            RiseSettingsOpened opened = RISE_SETTINGS_OPENED_EXISTING;
            if (rise_settings_open(pathUtf8.c_str(), &settings, &opened) != RISE_STATUS_OK) return false;
            handle_.reset(settings);
            opened_ = opened;
            return true;
        }

        [[nodiscard]] bool IsOpen() const noexcept { return handle_ != nullptr; }
        [[nodiscard]] RiseSettingsOpened Opened() const noexcept { return opened_; }

        [[nodiscard]] bool GetBool(const std::string& key) const
        {
            const auto value = Get(key);
            return value.ValueType() == winrt::Windows::Data::Json::JsonValueType::Boolean && value.GetBoolean();
        }

        [[nodiscard]] int64_t GetInt(const std::string& key) const
        {
            const auto value = Get(key);
            return value.ValueType() == winrt::Windows::Data::Json::JsonValueType::Number ? static_cast<int64_t>(value.GetNumber()) : 0;
        }

        [[nodiscard]] std::string GetString(const std::string& key) const
        {
            const auto value = Get(key);
            return value.ValueType() == winrt::Windows::Data::Json::JsonValueType::String ? winrt::to_string(value.GetString()) : std::string{};
        }

        // Throws RiseError (InvalidArgument) when the value does not fit the key.
        void Set(const std::string& key, bool value) const { SetJson(key, value ? "true" : "false"); }
        void Set(const std::string& key, int64_t value) const { SetJson(key, std::to_string(value)); }
        void Set(const std::string& key, const std::string& value) const { SetJson(key, Detail::Escape(value)); }

    private:
        [[nodiscard]] winrt::Windows::Data::Json::JsonValue Get(const std::string& key) const
        {
            Detail::Buffer json;
            Detail::Check(rise_settings_get(handle_.get(), key.c_str(), json.Out()));
            return Detail::ParseJson(json.Text());
        }

        void SetJson(const std::string& key, const std::string& json) const
        {
            Detail::Check(rise_settings_set(handle_.get(), key.c_str(), json.c_str()));
        }

        std::unique_ptr<RiseSettings, decltype(&rise_settings_close)> handle_{ nullptr, &rise_settings_close };
        RiseSettingsOpened opened_ = RISE_SETTINGS_OPENED_EXISTING;
    };
}
