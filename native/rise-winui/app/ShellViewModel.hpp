#pragma once

#include "ObservableObject.hpp"
#include "RiseCoreClient.hpp"
#include "PlaybackTiming.hpp"

#include <string>

namespace Rise::UI::ViewModels
{
    /// Native C++/WinRT MVVM ShellViewModel backed by Rust (`PlaybackQueueClient`).
    /// Keeps UI state decoupled from WinUI XAML controls so ShellWindow binds cleanly.
    class ShellViewModel final
#if RISE_HAS_WINRT_MVVM
        : public Mvvm::ObservableObject<ShellViewModel>
#endif
    {
    public:
        [[nodiscard]] const std::string& StreamAddress() const noexcept { return streamAddress_; }
        void SetStreamAddress(std::string value)
        {
            if (streamAddress_ == value) return;
            streamAddress_ = std::move(value);
            canOpenSource_ = !streamAddress_.empty();
#if RISE_HAS_WINRT_MVVM
            RaisePropertyChanged(L"StreamAddress");
            RaisePropertyChanged(L"CanOpenSource");
#endif
        }

        [[nodiscard]] bool CanOpenSource() const noexcept { return canOpenSource_; }
        [[nodiscard]] bool IsBusy() const noexcept { return isBusy_; }
        void SetIsBusy(bool value)
        {
            if (isBusy_ == value) return;
            isBusy_ = value;
#if RISE_HAS_WINRT_MVVM
            RaisePropertyChanged(L"IsBusy");
#endif
        }

        [[nodiscard]] const std::string& StreamError() const noexcept { return streamError_; }
        void SetStreamError(std::string value)
        {
            if (streamError_ == value) return;
            streamError_ = std::move(value);
#if RISE_HAS_WINRT_MVVM
            RaisePropertyChanged(L"StreamError");
#endif
        }

        Rise::Native::PlaybackQueueClient& Queue() noexcept { return queue_; }
        Rise::Native::SeekScrubState& ScrubState() noexcept { return scrubState_; }

    private:
        std::string streamAddress_;
        std::string streamError_;
        bool canOpenSource_{ false };
        bool isBusy_{ false };
        Rise::Native::PlaybackQueueClient queue_;
        Rise::Native::SeekScrubState scrubState_;
    };
}
