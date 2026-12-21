#pragma once

#include "SettingsView.g.h"
#include "SettingsView.xaml.g.h"

#include <string>

namespace winrt::Rise::App::Cpp::implementation
{
    struct SettingsView : SettingsViewT<SettingsView>
    {
        SettingsView();

        void OnSettingToggled(
            winrt::Windows::Foundation::IInspectable const& sender,
            winrt::Microsoft::UI::Xaml::RoutedEventArgs const& args);

    private:
        void LoadFromRust();
        void SaveToRust();

        std::string settingsPath_;
        bool loading_{ false };
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct SettingsView : SettingsViewT<SettingsView, implementation::SettingsView>
    {
    };
}
