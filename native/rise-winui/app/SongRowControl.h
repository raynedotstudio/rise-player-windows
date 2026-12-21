#pragma once

#include "SongRowControl.g.h"
#include "SongRowControl.xaml.g.h"

namespace winrt::Rise::App::Cpp::implementation
{
    struct SongRowControl : SongRowControlT<SongRowControl>
    {
        SongRowControl();

        winrt::hstring TitleText();
        void TitleText(winrt::hstring const& value);

        winrt::hstring SubtitleText();
        void SubtitleText(winrt::hstring const& value);

        winrt::hstring DurationText();
        void DurationText(winrt::hstring const& value);
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct SongRowControl : SongRowControlT<SongRowControl, implementation::SongRowControl>
    {
    };
}
