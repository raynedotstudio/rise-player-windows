#pragma once

// Adapter declarations for https://github.com/lgztx96/CommunityToolkit.WinUI
// In C++/WinRT, lgztx96/CommunityToolkit.WinUI exposes types under XamlToolkit.WinUI.*.

#if __has_include(<winrt/XamlToolkit.WinUI.Controls.h>)
#include <winrt/XamlToolkit.WinUI.Controls.h>
#define RISE_HAS_CPP_COMMUNITY_TOOLKIT 1
#else
#define RISE_HAS_CPP_COMMUNITY_TOOLKIT 0
#endif

namespace Rise::UI::Toolkit
{
#if RISE_HAS_CPP_COMMUNITY_TOOLKIT
    using SettingsCard = winrt::XamlToolkit::WinUI::Controls::SettingsCard;
    using SettingsExpander = winrt::XamlToolkit::WinUI::Controls::SettingsExpander;
    using Segmented = winrt::XamlToolkit::WinUI::Controls::Segmented;
    using SegmentedItem = winrt::XamlToolkit::WinUI::Controls::SegmentedItem;
    using ColorPicker = winrt::XamlToolkit::WinUI::Controls::ColorPicker;
    using ColorPickerButton = winrt::XamlToolkit::WinUI::Controls::ColorPickerButton;
    using PropertySizer = winrt::XamlToolkit::WinUI::Controls::PropertySizer;
    using ContentSizer = winrt::XamlToolkit::WinUI::Controls::ContentSizer;
#endif
}
