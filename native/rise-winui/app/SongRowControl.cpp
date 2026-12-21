#include "pch.h"
#include "SongRowControl.h"
#if __has_include("SongRowControl.g.cpp")
#include "SongRowControl.g.cpp"
#endif
#if __has_include("SongRowControl.xaml.g.hpp")
#include "SongRowControl.xaml.g.hpp"
#endif

namespace winrt::Rise::App::Cpp::implementation
{
    SongRowControl::SongRowControl()
    {
        InitializeComponent();
    }

    winrt::hstring SongRowControl::TitleText()
    {
        return TitleBlock() ? TitleBlock().Text() : L"";
    }

    void SongRowControl::TitleText(winrt::hstring const& value)
    {
        if (TitleBlock()) TitleBlock().Text(value);
    }

    winrt::hstring SongRowControl::SubtitleText()
    {
        return SubtitleBlock() ? SubtitleBlock().Text() : L"";
    }

    void SongRowControl::SubtitleText(winrt::hstring const& value)
    {
        if (SubtitleBlock()) SubtitleBlock().Text(value);
    }

    winrt::hstring SongRowControl::DurationText()
    {
        return DurationBlock() ? DurationBlock().Text() : L"";
    }

    void SongRowControl::DurationText(winrt::hstring const& value)
    {
        if (DurationBlock()) DurationBlock().Text(value);
    }
}
