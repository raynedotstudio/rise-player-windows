#pragma once

#include "PlayerPage.g.h"
#include "PlayerPage.xaml.g.h"
#include "PlayerViewModel.hpp"

#include <memory>

namespace winrt::Rise::App::Cpp::implementation
{
    struct PlayerPage : PlayerPageT<PlayerPage>
    {
        PlayerPage();

        void BindViewModel(std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel);
        void Refresh();

    private:
        std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel_;
    };
}

namespace winrt::Rise::App::Cpp::factory_implementation
{
    struct PlayerPage : PlayerPageT<PlayerPage, implementation::PlayerPage>
    {
    };
}
