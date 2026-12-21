#pragma once

#include "MainWindow.g.h"
#include "MainWindow.xaml.g.h"
#include "PlayerViewModel.hpp"

#include <memory>

namespace winrt::Rise::App::Cpp::implementation
{
    struct MainWindow : MainWindowT<MainWindow>
    {
        MainWindow();

        ::Rise::UI::ViewModels::PlayerViewModel& ViewModel() noexcept { return *viewModel_; }

        void OnSourceSelectionChanged(
            winrt::Windows::Foundation::IInspectable const& sender,
            winrt::Microsoft::UI::Xaml::Controls::SelectionChangedEventArgs const& args);

    private:
        void SyncActiveView();

        std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel_{
            std::make_shared<::Rise::UI::ViewModels::PlayerViewModel>()
        };
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct MainWindow : MainWindowT<MainWindow, implementation::MainWindow>
    {
    };
}
