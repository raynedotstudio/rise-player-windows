#pragma once

#include "SeekBar.g.h"
#include "SeekBar.xaml.g.h"
#include "PlaybackTiming.hpp"

#include <functional>

namespace winrt::Rise::App::Cpp::implementation
{
    struct SeekBar : SeekBarT<SeekBar>
    {
        SeekBar();

        double PositionSeconds() const noexcept { return positionSeconds_; }
        void PositionSeconds(double value);

        double DurationSeconds() const noexcept { return durationSeconds_; }
        void DurationSeconds(double value);

        void SetOnSeek(std::function<void(double)> callback) { onSeek_ = std::move(callback); }

        void OnSliderValueChanged(
            winrt::Windows::Foundation::IInspectable const& sender,
            winrt::Microsoft::UI::Xaml::Controls::Primitives::RangeBaseValueChangedEventArgs const& args);

    private:
        double positionSeconds_{ 0.0 };
        double durationSeconds_{ 0.0 };
        bool updating_{ false };
        std::function<void(double)> onSeek_;
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct SeekBar : SeekBarT<SeekBar, implementation::SeekBar>
    {
    };
}
