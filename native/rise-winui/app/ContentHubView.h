#pragma once

#include "ContentHubView.g.h"
#include "ContentHubView.xaml.g.h"
#include "RiseCoreClient.hpp"

#include <functional>
#include <string>
#include <vector>

namespace winrt::Rise::App::Cpp::implementation
{
    struct ContentHubView : ContentHubViewT<ContentHubView>
    {
        ContentHubView();

        void SetOnPlayMedia(std::function<void(std::string const&)> callback)
        {
            onPlayMedia_ = std::move(callback);
        }

        void OnSearchTextChanged(
            winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBox const& sender,
            winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBoxTextChangedEventArgs const& args);
        void OnSearchQuerySubmitted(
            winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBox const& sender,
            winrt::Microsoft::UI::Xaml::Controls::AutoSuggestBoxQuerySubmittedEventArgs const& args);
        void OnFilterSelectionChanged(
            winrt::Windows::Foundation::IInspectable const& sender,
            winrt::Microsoft::UI::Xaml::Controls::SelectionChangedEventArgs const& args);
        void OnLibraryItemClick(
            winrt::Windows::Foundation::IInspectable const& sender,
            winrt::Microsoft::UI::Xaml::Controls::ItemClickEventArgs const& args);

    private:
        void ReloadItems(std::string const& queryUtf8);

        ::Rise::Native::LibraryDbClient db_;
        std::vector<::Rise::Native::LibraryItem> items_;
        std::function<void(std::string const&)> onPlayMedia_;
        int32_t filterIndex_{ 0 };
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct ContentHubView : ContentHubViewT<ContentHubView, implementation::ContentHubView>
    {
    };
}
