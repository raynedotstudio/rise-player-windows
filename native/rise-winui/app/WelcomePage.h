#pragma once

#include "WelcomePage.g.h"
#include "WelcomePage.xaml.g.h"

#include <functional>

namespace winrt::Rise::App::Cpp::implementation
{
    struct WelcomePage : WelcomePageT<WelcomePage>
    {
        WelcomePage();

        void SetOnCompleted(std::function<void()> callback) { onCompleted_ = std::move(callback); }
        void OnGetStartedClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&);

    private:
        std::function<void()> onCompleted_;
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct WelcomePage : WelcomePageT<WelcomePage, implementation::WelcomePage>
    {
    };
}
