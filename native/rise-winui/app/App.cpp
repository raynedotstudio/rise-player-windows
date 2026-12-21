#include "pch.h"
#include "App.h"
#if __has_include("XamlMetaDataProvider.g.cpp")
#include "XamlMetaDataProvider.g.cpp"
#endif
#include "MainWindow.h"

using namespace winrt;
using namespace Microsoft::UI::Xaml;

namespace winrt::Rise::App::Cpp::implementation
{
    void App::OnLaunched(LaunchActivatedEventArgs const&)
    {
        window_ = make<MainWindow>();
        window_.Activate();
    }
}
