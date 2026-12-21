#include "pch.h"
#include "SeekBar.h"
#if __has_include("SeekBar.g.cpp")
#include "SeekBar.g.cpp"
#endif
#if __has_include("SeekBar.xaml.g.hpp")
#include "SeekBar.xaml.g.hpp"
#endif

#include <algorithm>

namespace winrt::Rise::App::Cpp::implementation
{
    SeekBar::SeekBar()
    {
        InitializeComponent();
    }

    void SeekBar::PositionSeconds(double value)
    {
        positionSeconds_ = (std::max)(0.0, value);
        updating_ = true;
        if (SeekSlider()) SeekSlider().Value(positionSeconds_);
        if (ElapsedText())
        {
            const auto ms = static_cast<uint64_t>(positionSeconds_ * 1000.0);
            ElapsedText().Text(winrt::to_hstring(::Rise::Native::FormatTime(ms)));
        }
        updating_ = false;
    }

    void SeekBar::DurationSeconds(double value)
    {
        durationSeconds_ = (std::max)(0.0, value);
        updating_ = true;
        if (SeekSlider()) SeekSlider().Maximum(durationSeconds_ > 0.0 ? durationSeconds_ : 100.0);
        if (DurationText())
        {
            const auto ms = static_cast<uint64_t>(durationSeconds_ * 1000.0);
            DurationText().Text(winrt::to_hstring(::Rise::Native::FormatTime(ms)));
        }
        updating_ = false;
    }

    void SeekBar::OnSliderValueChanged(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::Controls::Primitives::RangeBaseValueChangedEventArgs const& args)
    {
        if (updating_) return;
        positionSeconds_ = args.NewValue();
        if (onSeek_) onSeek_(positionSeconds_);
    }
}
