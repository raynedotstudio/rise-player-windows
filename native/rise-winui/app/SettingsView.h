#pragma once

#include "SettingsView.g.h"
#include "SettingsView.xaml.g.h"
#include "RiseCoreClient.hpp"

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
        ::Rise::Native::SettingsClient settings_;

        // The same keys the other shells use, so every shell reads one settings format.
        static constexpr const char* KeyCrossfade = "Player.Crossfade.Enabled";
        static constexpr const char* KeyEmbedSubtitles = "Player.Subtitles.EmbedExternal";
        static constexpr const char* KeyStreaming = "Player.Stream.Enabled";
        bool loading_{ false };
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct SettingsView : SettingsViewT<SettingsView, implementation::SettingsView>
    {
    };
}
