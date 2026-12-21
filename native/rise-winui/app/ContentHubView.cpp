#include "pch.h"
#include "ContentHubView.h"
#if __has_include("ContentHubView.g.cpp")
#include "ContentHubView.g.cpp"
#endif
#if __has_include("ContentHubView.xaml.g.hpp")
#include "ContentHubView.xaml.g.hpp"
#endif

#include <cstdlib>
#include <filesystem>

namespace winrt::Rise::App::Cpp::implementation
{
    namespace
    {
        std::string DefaultLibraryDbPath()
        {
            char* buf = nullptr;
            size_t len = 0;
            if (_dupenv_s(&buf, &len, "LOCALAPPDATA") == 0 && buf != nullptr)
            {
                std::filesystem::path dir = std::filesystem::path(buf) / "RiseMediaPlayer";
                std::free(buf);
                std::error_code ec;
                std::filesystem::create_directories(dir, ec);
                return (dir / "RiseLibrary.db").string();
            }
            return "RiseLibrary.db";
        }
    }

    ContentHubView::ContentHubView()
    {
        InitializeComponent();
        db_.Open(DefaultLibraryDbPath());
        ReloadItems("");
    }

    void ContentHubView::OnSearchTextChanged(
        winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBox const& sender,
        winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBoxTextChangedEventArgs const& args)
    {
        if (args.Reason() == winrt::Microsoft::UI::Xaml::Controls::AutoSuggestionBoxTextChangeReason::UserInput)
        {
            ReloadItems(winrt::to_string(sender.Text()));
        }
    }

    void ContentHubView::OnSearchQuerySubmitted(
        winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBox const&,
        winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBoxQuerySubmittedEventArgs const& args)
    {
        const auto query = winrt::to_string(args.QueryText());
        if (rise_is_apple_music_url(query.c_str()) != 0 || rise_parse_spotify_url(query.c_str(), nullptr, nullptr) != 0)
        {
            if (onPlayMedia_) onPlayMedia_(query);
            return;
        }
        ReloadItems(query);
    }

    void ContentHubView::OnFilterSelectionChanged(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::Controls::SelectionChangedEventArgs const&)
    {
        if (!LibraryFilterSegmented()) return;
        filterIndex_ = LibraryFilterSegmented().SelectedIndex();
        const auto query = LibrarySearchBox() ? winrt::to_string(LibrarySearchBox().Text()) : std::string{};
        ReloadItems(query);
    }

    void ContentHubView::OnLibraryItemClick(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::Controls::ItemClickEventArgs const& args)
    {
        if (!LibraryItemsList() || !onPlayMedia_) return;
        const auto clicked = args.ClickedItem();
        uint32_t idx = 0;
        if (LibraryItemsList().Items().IndexOf(clicked, idx) && idx < items_.size())
        {
            onPlayMedia_(items_[idx].Path);
        }
    }

    void ContentHubView::ReloadItems(std::string const& queryUtf8)
    {
        if (!LibraryItemsList()) return;
        LibraryItemsList().Items().Clear();
        items_.clear();

        if (!db_.IsOpen()) return;
        size_t total = 0;
        auto all = db_.Query(queryUtf8, 0, 200, &total);
        const bool videosOnly = (filterIndex_ == 3);

        for (auto& item : all)
        {
            if (videosOnly && !item.IsVideo) continue;
            if (!videosOnly && item.IsVideo) continue;
            std::string label = item.Title.empty() ? item.Path : item.Title;
            if (!item.Artist.empty()) label += " — " + item.Artist;
            LibraryItemsList().Items().Append(winrt::box_value(winrt::to_hstring(label)));
            items_.push_back(std::move(item));
        }

        if (LibraryStatsCard())
        {
            const std::string desc = std::to_string(items_.size()) + " items shown (" + std::to_string(total) + " indexed in SQLite)";
            LibraryStatsCard().Description(winrt::box_value(winrt::to_hstring(desc)));
        }
    }
}
