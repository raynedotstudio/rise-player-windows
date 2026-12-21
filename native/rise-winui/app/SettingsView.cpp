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
        const std::string raw = ::Rise::Native::LoadSettingsJson(settingsPath_);
        JsonObject obj;
        if (!raw.empty() && JsonObject::TryParse(winrt::to_hstring(raw), obj))
        {
            if (CrossfadeToggle() && obj.HasKey(L"crossfade_enabled"))
            {
                CrossfadeToggle().IsOn(obj.GetNamedBoolean(L"crossfade_enabled"));
            }
            if (SubtitlesToggle() && obj.HasKey(L"embed_external_subtitles"))
            {
                SubtitlesToggle().IsOn(obj.GetNamedBoolean(L"embed_external_subtitles"));
            }
            if (StreamingToggle() && obj.HasKey(L"streaming_enabled"))
            {
                StreamingToggle().IsOn(obj.GetNamedBoolean(L"streaming_enabled"));
            }
        }
        loading_ = false;
    }

    void SettingsView::SaveToRust()
    {
        const std::string existing = ::Rise::Native::LoadSettingsJson(settingsPath_);
        JsonObject obj;
        if (existing.empty() || !JsonObject::TryParse(winrt::to_hstring(existing), obj))
        {
            obj = JsonObject{};
        }
        if (CrossfadeToggle())
            obj.SetNamedValue(L"crossfade_enabled", JsonValue::CreateBooleanValue(CrossfadeToggle().IsOn()));
        if (SubtitlesToggle())
            obj.SetNamedValue(L"embed_external_subtitles", JsonValue::CreateBooleanValue(SubtitlesToggle().IsOn()));
        if (StreamingToggle())
            obj.SetNamedValue(L"streaming_enabled", JsonValue::CreateBooleanValue(StreamingToggle().IsOn()));

        ::Rise::Native::SaveSettingsJson(settingsPath_, winrt::to_string(obj.Stringify()));
    }

    void SettingsView::OnSettingToggled(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::RoutedEventArgs const&)
    {
        if (loading_) return;
        SaveToRust();
    }
}
