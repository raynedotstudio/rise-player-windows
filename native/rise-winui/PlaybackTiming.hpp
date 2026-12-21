#pragma once

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <format>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace Rise::Native
{
    struct ChapterItem
    {
        std::string Title;
        double TimeMs{};
        double EndMs{};
    };

    inline std::string FormatTime(int64_t milliseconds)
    {
        const int64_t clamped = std::max<int64_t>(0, milliseconds);
        const int64_t totalSeconds = clamped / 1000;
        const int64_t seconds = totalSeconds % 60;
        const int64_t totalMinutes = totalSeconds / 60;
        const int64_t minutes = totalMinutes % 60;
        const int64_t hours = totalMinutes / 60;

        if (hours >= 1)
        {
            return std::format("{}:{:02}:{:02}", hours, minutes, seconds);
        }
        return std::format("{}:{:02}", totalMinutes, seconds);
    }

    inline std::optional<ChapterItem> ChapterAt(const std::vector<ChapterItem>& chapters, double positionMs)
    {
        std::optional<ChapterItem> current;
        for (const auto& chapter : chapters)
        {
            if (chapter.TimeMs > positionMs) break;
            current = chapter;
        }
        return current;
    }

    inline bool VideoFitsArea(double videoAspect, double areaWidth, double areaHeight) noexcept
    {
        if (videoAspect <= 0.0 || areaWidth <= 0.0 || areaHeight <= 0.0) return false;
        return std::abs(areaWidth / areaHeight - videoAspect) / videoAspect < 0.01;
    }

    class SeekScrubState final
    {
    public:
        using Clock = std::chrono::steady_clock;

        explicit SeekScrubState(std::chrono::milliseconds interval = std::chrono::milliseconds(500)) noexcept
            : liveSeekInterval_(interval)
        {
        }

        [[nodiscard]] bool IsScrubbing() const noexcept { return isScrubbing_; }

        void Begin() noexcept
        {
            isScrubbing_ = true;
            hasLastLiveSeek_ = false;
        }

        void End() noexcept { isScrubbing_ = false; }

        bool ShouldLiveSeek(Clock::time_point now) noexcept
        {
            if (!isScrubbing_) return false;
            if (hasLastLiveSeek_ && (now - lastLiveSeek_) < liveSeekInterval_) return false;
            lastLiveSeek_ = now;
            hasLastLiveSeek_ = true;
            return true;
        }

        static double RatioFromTrackPosition(double trackPosition, double trackWidth) noexcept
        {
            return std::clamp(trackPosition / std::max(1.0, trackWidth), 0.0, 1.0);
        }

        static double SliderRatio(double value, double maximum) noexcept
        {
            return maximum > 0.0 ? std::clamp(value / maximum, 0.0, 1.0) : 0.0;
        }

    private:
        std::chrono::milliseconds liveSeekInterval_;
        Clock::time_point lastLiveSeek_{};
        bool hasLastLiveSeek_{ false };
        bool isScrubbing_{ false };
    };
}
