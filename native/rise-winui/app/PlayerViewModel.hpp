#pragma once

#include "ObservableObject.hpp"
#include "PlaybackTiming.hpp"
#include "RiseCoreClient.hpp"

#include <algorithm>
#include <filesystem>
#include <string>
#include <unordered_map>
#include <vector>

namespace Rise::UI::ViewModels
{
    enum class NavSection : int32_t
    {
        Library = 0,
        Player = 1,
        Settings = 2
    };

    /// Pure MVVM view model for media playback, queue navigation, and settings.
    /// Delegates the engine (libmpv) and the queue to the shared Rust core (`rise_core.dll`).
    class PlayerViewModel final
#if RISE_HAS_WINRT_MVVM
        : public Mvvm::ObservableObject<PlayerViewModel>
#endif
    {
    public:
        PlayerViewModel() = default;

        bool InitializeMpv(const std::string& libmpvPathUtf8) noexcept
        {
            if (mpv_.IsOpen()) return true;
            return mpv_.Open(libmpvPathUtf8, { { "vo", "gpu" }, { "keep-open", "yes" }, { "idle", "yes" } });
        }

        void SetQueue(const std::vector<std::string>& pathsUtf8, size_t startIndex = 0)
        {
            queuePaths_ = pathsUtf8;
            if (queue_.Replace(pathsUtf8, startIndex) && startIndex < pathsUtf8.size())
            {
                OpenMedia(pathsUtf8[startIndex]);
            }
            PreloadAdjacentTracks();
            RaisePropertyChangedIfEnabled(L"QueueCount");
        }

        bool OpenMedia(const std::string& pathOrUrlUtf8)
        {
            if (pathOrUrlUtf8.empty()) return false;
            currentSource_ = pathOrUrlUtf8;
            hasMedia_ = true;
            errorMessage_.clear();

            if (auto tags = ReadCachedTags(pathOrUrlUtf8))
            {
                title_ = tags->Title.empty() ? FilenameFallback(pathOrUrlUtf8) : tags->Title;
                artist_ = tags->Artist;
                album_ = tags->Album;
                durationSeconds_ = static_cast<double>(tags->DurationMs) / 1000.0;
                isVideo_ = tags->IsVideo;
            }
            else
            {
                title_ = FilenameFallback(pathOrUrlUtf8);
                artist_.clear();
                album_.clear();
                durationSeconds_ = 0.0;
                isVideo_ = false;
            }

            isSpherical_ = Rise::Native::IsSphericalVideoFile(pathOrUrlUtf8);
            positionSeconds_ = 0.0;

            if (mpv_.IsOpen())
            {
                if (preloadedNextPath_ == pathOrUrlUtf8)
                {
                    mpv_.Command({ "playlist-next" });
                }
                else
                {
                    mpv_.Command({ "loadfile", pathOrUrlUtf8, "replace" });
                }
                mpv_.SetPropertyString("pause", "no");
                isPlaying_ = true;
            }
            else
            {
                isPlaying_ = false;
            }
            preloadedNextPath_.clear();

            NotifyTrackChanged();
            return true;
        }

        void TogglePlayPause()
        {
            if (!hasMedia_) return;
            isPlaying_ = !isPlaying_;
            if (mpv_.IsOpen())
            {
                mpv_.SetPropertyString("pause", isPlaying_ ? "no" : "yes");
            }
            RaisePropertyChangedIfEnabled(L"IsPlaying");
        }

        void NextTrack()
        {
            if (queue_.StepNext(repeatMode_ == 1, isShuffling_))
            {
                const size_t idx = queue_.Index();
                if (idx < queuePaths_.size())
                {
                    OpenMedia(queuePaths_[idx]);
                    PreloadAdjacentTracks();
                }
                RaisePropertyChangedIfEnabled(L"QueueIndex");
            }
        }

        // Called when the engine reports the current track finished on its own.
        void OnTrackEnded()
        {
            if (!hasMedia_) return;
            switch (queue_.TrackEndAction(static_cast<uint8_t>(repeatMode_), isShuffling_))
            {
            case RISE_TRACK_END_REPLAY_CURRENT:
                if (queue_.Index() < queuePaths_.size()) OpenMedia(queuePaths_[queue_.Index()]);
                break;
            case RISE_TRACK_END_ADVANCE:
                NextTrack();
                break;
            default:
                isPlaying_ = false;
                RaisePropertyChangedIfEnabled(L"IsPlaying");
                break;
            }
        }

        void PreviousTrack()
        {
            if (queue_.StepPrevious(repeatMode_ == 1, isShuffling_))
            {
                const size_t idx = queue_.Index();
                if (idx < queuePaths_.size())
                {
                    OpenMedia(queuePaths_[idx]);
                    PreloadAdjacentTracks();
                }
                RaisePropertyChangedIfEnabled(L"QueueIndex");
            }
        }

        void SeekSeconds(double targetSeconds)
        {
            const double clamped = std::clamp(targetSeconds, 0.0, (std::max)(0.0, durationSeconds_));
            positionSeconds_ = clamped;
            if (mpv_.IsOpen())
            {
                mpv_.Command({ "seek", std::to_string(clamped), "absolute" });
            }
            RaisePropertyChangedIfEnabled(L"PositionSeconds");
        }

        void SetVolume(double volume01)
        {
            volume_ = std::clamp(volume01, 0.0, 1.0);
            if (mpv_.IsOpen())
            {
                mpv_.SetPropertyString("volume", std::to_string(static_cast<int>(volume_ * 100.0)));
            }
            RaisePropertyChangedIfEnabled(L"Volume");
        }

        void ToggleMute()
        {
            isMuted_ = !isMuted_;
            if (mpv_.IsOpen())
            {
                mpv_.SetPropertyString("mute", isMuted_ ? "yes" : "no");
            }
            RaisePropertyChangedIfEnabled(L"IsMuted");
        }

        void CycleRepeatMode()
        {
            repeatMode_ = Rise::Native::NextRepeatMode(repeatMode_, queue_.Count() > 1);
            RaisePropertyChangedIfEnabled(L"RepeatMode");
        }

        void ToggleShuffle()
        {
            isShuffling_ = !isShuffling_;
            RaisePropertyChangedIfEnabled(L"IsShuffling");
        }

        void ToggleFitMode()
        {
            // Fill and Fit (1 and 0) are the two modes the toggle switches between: a view concern.
            fitMode_ = fitMode_ == 1 ? 0 : 1;
            RaisePropertyChangedIfEnabled(L"FitMode");
        }

        void SetActiveSection(NavSection section)
        {
            if (activeSection_ == section) return;
            activeSection_ = section;
            RaisePropertyChangedIfEnabled(L"ActiveSection");
        }

        [[nodiscard]] NavSection ActiveSection() const noexcept { return activeSection_; }
        [[nodiscard]] bool HasMedia() const noexcept { return hasMedia_; }
        [[nodiscard]] bool IsPlaying() const noexcept { return isPlaying_; }
        [[nodiscard]] bool IsVideo() const noexcept { return isVideo_; }
        [[nodiscard]] bool IsSpherical() const noexcept { return isSpherical_; }
        [[nodiscard]] bool IsMuted() const noexcept { return isMuted_; }
        [[nodiscard]] bool IsShuffling() const noexcept { return isShuffling_; }
        [[nodiscard]] uint8_t RepeatMode() const noexcept { return repeatMode_; }
        [[nodiscard]] uint8_t FitMode() const noexcept { return fitMode_; }
        [[nodiscard]] double Volume() const noexcept { return volume_; }
        [[nodiscard]] double PositionSeconds() const noexcept { return positionSeconds_; }
        [[nodiscard]] double DurationSeconds() const noexcept { return durationSeconds_; }
        [[nodiscard]] size_t QueueCount() const noexcept { return queue_.Count(); }
        [[nodiscard]] size_t QueueIndex() const noexcept { return queue_.Index(); }
        [[nodiscard]] const std::string& Title() const noexcept { return title_; }
        [[nodiscard]] const std::string& Artist() const noexcept { return artist_; }
        [[nodiscard]] const std::string& Album() const noexcept { return album_; }
        [[nodiscard]] const std::string& CurrentSource() const noexcept { return currentSource_; }
        [[nodiscard]] const std::string& ErrorMessage() const noexcept { return errorMessage_; }
        [[nodiscard]] Rise::Native::SeekScrubState& ScrubState() noexcept { return scrubState_; }

    private:
        static std::string FilenameFallback(const std::string& pathUtf8)
        {
            try
            {
                const auto p = std::filesystem::path(pathUtf8);
                if (p.has_stem()) return p.stem().string();
            }
            catch (...) {}
            return pathUtf8;
        }

        void NotifyTrackChanged()
        {
            RaisePropertyChangedIfEnabled(L"HasMedia");
            RaisePropertyChangedIfEnabled(L"IsPlaying");
            RaisePropertyChangedIfEnabled(L"IsVideo");
            RaisePropertyChangedIfEnabled(L"IsSpherical");
            RaisePropertyChangedIfEnabled(L"Title");
            RaisePropertyChangedIfEnabled(L"Artist");
            RaisePropertyChangedIfEnabled(L"Album");
            RaisePropertyChangedIfEnabled(L"PositionSeconds");
            RaisePropertyChangedIfEnabled(L"DurationSeconds");
        }

        void RaisePropertyChangedIfEnabled([[maybe_unused]] const wchar_t* propertyName)
        {
#if RISE_HAS_WINRT_MVVM
            RaisePropertyChanged(propertyName);
#endif
        }

        std::optional<Rise::Native::MediaTags> ReadCachedTags(const std::string& pathUtf8)
        {
            if (auto it = tagCache_.find(pathUtf8); it != tagCache_.end())
            {
                return it->second;
            }
            auto tags = Rise::Native::ReadMediaTags(pathUtf8, false);
            if (tags)
            {
                if (tagCache_.size() >= 64) tagCache_.clear();
                tagCache_.emplace(pathUtf8, *tags);
            }
            return tags;
        }

        void PreloadAdjacentTracks()
        {
            const auto nextIdx = queue_.PreloadIndex(static_cast<uint8_t>(repeatMode_), isShuffling_);
            if (nextIdx && *nextIdx < queuePaths_.size())
            {
                const auto& nextPath = queuePaths_[*nextIdx];
                (void)ReadCachedTags(nextPath);
                if (mpv_.IsOpen() && preloadedNextPath_ != nextPath)
                {
                    mpv_.Command({ "playlist-clear" });
                    if (mpv_.Command({ "loadfile", nextPath, "append" }))
                    {
                        preloadedNextPath_ = nextPath;
                    }
                }
            }
            const size_t cur = queue_.Index();
            if (cur > 0 && cur - 1 < queuePaths_.size())
            {
                (void)ReadCachedTags(queuePaths_[cur - 1]);
            }
        }

        Rise::Native::MpvEngineClient mpv_;
        Rise::Native::PlaybackQueueClient queue_;
        Rise::Native::SeekScrubState scrubState_;
        std::vector<std::string> queuePaths_;
        std::unordered_map<std::string, Rise::Native::MediaTags> tagCache_;
        std::string preloadedNextPath_;

        NavSection activeSection_{ NavSection::Library };
        std::string currentSource_;
        std::string title_{ "Nothing Playing" };
        std::string artist_;
        std::string album_;
        std::string errorMessage_;
        double positionSeconds_{ 0.0 };
        double durationSeconds_{ 0.0 };
        double volume_{ 1.0 };
        uint8_t repeatMode_{ 0 };
        uint8_t fitMode_{ 0 };
        bool hasMedia_{ false };
        bool isPlaying_{ false };
        bool isVideo_{ false };
        bool isSpherical_{ false };
        bool isMuted_{ false };
        bool isShuffling_{ false };
    };
}
