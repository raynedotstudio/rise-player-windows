#pragma once

#include "PlaybackTransport.g.h"
#include "PlaybackTransport.xaml.g.h"
#include "PlayerViewModel.hpp"

#include <functional>
#include <memory>

namespace winrt::Rise::App::Cpp::implementation
{
    struct PlaybackTransport : PlaybackTransportT<PlaybackTransport>
    {
        PlaybackTransport();

        bool IsPlaying() const noexcept { return isPlaying_; }
        void IsPlaying(bool value);

        void BindViewModel(std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel, std::function<void()> onStateChanged)
        {
            viewModel_ = std::move(viewModel);
            onStateChanged_ = std::move(onStateChanged);
            if (viewModel_) IsPlaying(viewModel_->IsPlaying());
        }

        void OnPlayPauseClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);
        void OnNextClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);
        void OnPrevClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);
        void OnShuffleClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);
        void OnRepeatClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);

    private:
        std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel_;
        std::function<void()> onStateChanged_;
        bool isPlaying_{ false };
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct PlaybackTransport : PlaybackTransportT<PlaybackTransport, implementation::PlaybackTransport>
    {
    };
}
