#include "pch.h"
#include "MainWindow.h"
#if __has_include("MainWindow.g.cpp")
#include "MainWindow.g.cpp"
#endif
#if __has_include("MainWindow.xaml.g.hpp")
#include "MainWindow.xaml.g.hpp"
#endif
#include "ContentHubView.h"
#include "PlayerPage.h"

using namespace winrt::Microsoft::UI::Xaml;

namespace winrt::Rise::App::Cpp::implementation
{
    MainWindow::MainWindow()
    {
        InitializeComponent();
        viewModel_->InitializeMpv("libmpv-2.dll");

        if (PlayerView())
        {
            if (auto impl = winrt::get_self<PlayerPage>(PlayerView()))
            {
                impl->BindViewModel(viewModel_);
            }
        }
        if (LibraryView())
        {
            if (auto impl = winrt::get_self<ContentHubView>(LibraryView()))
            {
                impl->SetOnPlayMedia([this](std::string const& pathOrUrl)
                {
                    if (!viewModel_->OpenMedia(pathOrUrl)) return;
                    if (SourceSelector()) SourceSelector().SelectedIndex(1);
                    if (PlayerView())
                    {
                        if (auto playerImpl = winrt::get_self<PlayerPage>(PlayerView()))
                        {
                            playerImpl->Refresh();
                        }
                    }
                });
            }
        }

        SyncActiveView();
    }

    void MainWindow::OnSourceSelectionChanged(
        winrt::Windows::Foundation::IInspectable const&,
        winrt::Microsoft::UI::Xaml::Controls::SelectionChangedEventArgs const&)
    {
        if (!SourceSelector()) return;
        const int32_t idx = SourceSelector().SelectedIndex();
        viewModel_->SetActiveSection(static_cast<::Rise::UI::ViewModels::NavSection>(
            idx >= 0 && idx <= 2 ? idx : 0));
        SyncActiveView();
    }

    void MainWindow::SyncActiveView()
    {
        const auto section = viewModel_->ActiveSection();
        if (LibraryView())
            LibraryView().Visibility(section == ::Rise::UI::ViewModels::NavSection::Library ? Visibility::Visible : Visibility::Collapsed);
        if (PlayerView())
            PlayerView().Visibility(section == ::Rise::UI::ViewModels::NavSection::Player ? Visibility::Visible : Visibility::Collapsed);
        if (SettingsPanel())
            SettingsPanel().Visibility(section == ::Rise::UI::ViewModels::NavSection::Settings ? Visibility::Visible : Visibility::Collapsed);
    }
}
