#pragma once

#include "App.xaml.g.h"

namespace winrt::Rise::App::Cpp::implementation
{
    struct App : AppT<App>
    {
        App() noexcept = default;
        void OnLaunched(Microsoft::UI::Xaml::LaunchActivatedEventArgs const&);

    private:
        Microsoft::UI::Xaml::Window window_{ nullptr };
    };
}
