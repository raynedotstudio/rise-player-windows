#include "pch.h"
#include "SettingsView.h"
#if __has_include("SettingsView.g.cpp")
#include "SettingsView.g.cpp"
#endif
#if __has_include("SettingsView.xaml.g.hpp")
#include "SettingsView.xaml.g.hpp"
#endif
#include "RiseCoreClient.hpp"

#include <winrt/Windows.Data.Json.h>
#include <cstdlib>
#include <filesystem>

using namespace winrt::Windows::Data::Json;

namespace winrt::Rise::App::Cpp::implementation
{
    namespace
    {
        std::string DefaultSettingsPath()
        {
            char* buf = nullptr;
            size_t len = 0;
            if (_dupenv_s(&buf, &len, "LOCALAPPDATA") == 0 && buf != nullptr)
            {
                std::filesystem::path dir = std::filesystem::path(buf) / "RiseMediaPlayer";
                std::free(buf);
                std::error_code ec;
                std::filesystem::create_directories(dir, ec);
                return (dir / "settings.json").string();
            }
            return "settings.json";
        }
    }

    SettingsView::SettingsView()
    {
        InitializeComponent();
        settingsPath_ = DefaultSettingsPath();
        LoadFromRust();
    }

    void SettingsView::LoadFromRust()
    {
        loading_ = true;
        if (settings_.IsOpen() || settings_.Open(settingsPath_))
        {
            if (CrossfadeToggle()) CrossfadeToggle().IsOn(settings_.GetBool(KeyCrossfade));
            if (SubtitlesToggle()) SubtitlesToggle().IsOn(settings_.GetBool(KeyEmbedSubtitles));
            if (StreamingToggle()) StreamingToggle().IsOn(settings_.GetBool(KeyStreaming));
        }
        loading_ = false;
    }

    void SettingsView::SaveToRust()
    {
        if (!settings_.IsOpen()) return;
        try
        {
            if (CrossfadeToggle()) settings_.Set(KeyCrossfade, static_cast<bool>(CrossfadeToggle().IsOn()));
            if (SubtitlesToggle()) settings_.Set(KeyEmbedSubtitles, static_cast<bool>(SubtitlesToggle().IsOn()));
            if (StreamingToggle()) settings_.Set(KeyStreaming, static_cast<bool>(StreamingToggle().IsOn()));
        }
        catch (const ::Rise::Native::RiseError&)
        {
            // Best-effort, like the other shells: a refused or failed write keeps the old value.
        }
    }

    void SettingsView::OnSettingToggled(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (loading_) return;
        SaveToRust();
    }
}
