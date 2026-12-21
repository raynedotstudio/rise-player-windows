#include "pch.h"
#include "WelcomePage.h"
#if __has_include("WelcomePage.g.cpp")
#include "WelcomePage.g.cpp"
#endif
#if __has_include("WelcomePage.xaml.g.hpp")
#include "WelcomePage.xaml.g.hpp"
#endif

namespace winrt::Rise::App::Cpp::implementation
{
    WelcomePage::WelcomePage()
    {
        InitializeComponent();
    }

    void WelcomePage::OnGetStartedClick(winrt::Windows::Foundation::IInspectable const&, winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (onCompleted_) onCompleted_();
    }
}
