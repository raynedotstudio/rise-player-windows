#include "pch.h"
#include "PlaybackTransport.h"
#if __has_include("PlaybackTransport.g.cpp")
#include "PlaybackTransport.g.cpp"
#endif
#if __has_include("PlaybackTransport.xaml.g.hpp")
#include "PlaybackTransport.xaml.g.hpp"
#endif

namespace winrt::Rise::App::Cpp::implementation
{
    PlaybackTransport::PlaybackTransport()
    {
        InitializeComponent();
    }

    void PlaybackTransport::IsPlaying(bool value)
    {
        isPlaying_ = value;
        if (PlayPauseIcon())
        {
            PlayPauseIcon().Glyph(isPlaying_ ? L"\uE769" : L"\uE768");
        }
    }

    void PlaybackTransport::OnPlayPauseClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (!viewModel_) return;
        viewModel_->TogglePlayPause();
        IsPlaying(viewModel_->IsPlaying());
        if (onStateChanged_) onStateChanged_();
    }

    void PlaybackTransport::OnNextClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (!viewModel_) return;
        viewModel_->NextTrack();
        if (onStateChanged_) onStateChanged_();
    }

    void PlaybackTransport::OnPrevClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (!viewModel_) return;
        viewModel_->PreviousTrack();
        if (onStateChanged_) onStateChanged_();
    }

    void PlaybackTransport::OnShuffleClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (!viewModel_) return;
        viewModel_->ToggleShuffle();
        if (onStateChanged_) onStateChanged_();
    }

    void PlaybackTransport::OnRepeatClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (!viewModel_) return;
        viewModel_->CycleRepeatMode();
        if (onStateChanged_) onStateChanged_();
    }
}
