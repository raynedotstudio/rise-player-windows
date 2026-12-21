#include "pch.h"
#include "PlayerPage.h"
#if __has_include("PlayerPage.g.cpp")
#include "PlayerPage.g.cpp"
#endif
#if __has_include("PlayerPage.xaml.g.hpp")
#include "PlayerPage.xaml.g.hpp"
#endif
#include "PlaybackTransport.h"
#include "SeekBar.h"

namespace winrt::Rise::App::Cpp::implementation
{
    PlayerPage::PlayerPage()
    {
        InitializeComponent();
    }

    void PlayerPage::BindViewModel(std::shared_ptr<::Rise::UI::ViewModels::PlayerViewModel> viewModel)
    {
        viewModel_ = std::move(viewModel);
        if (TransportControl())
        {
            if (auto transport = winrt::get_self<PlaybackTransport>(TransportControl()))
            {
                transport->BindViewModel(viewModel_, [this]() { Refresh(); });
            }
        }
        if (SeekBarControl())
        {
            if (auto seekBar = winrt::get_self<SeekBar>(SeekBarControl()))
            {
                seekBar->SetOnSeek([this](double seconds)
                {
                    if (viewModel_) viewModel_->SeekSeconds(seconds);
                });
            }
        }
        Refresh();
    }

    void PlayerPage::Refresh()
    {
        if (!viewModel_) return;

        if (TrackTitleText())
        {
            TrackTitleText().Text(winrt::to_hstring(viewModel_->Title()));
        }
        if (TrackSubtitleText())
        {
            const std::string sub = viewModel_->Artist().empty()
                ? (viewModel_->HasMedia() ? viewModel_->CurrentSource() : std::string("Select a track or video from your library"))
                : (viewModel_->Album().empty() ? viewModel_->Artist() : viewModel_->Artist() + " • " + viewModel_->Album());
            TrackSubtitleText().Text(winrt::to_hstring(sub));
        }
        if (TransportControl())
        {
            if (auto transport = winrt::get_self<PlaybackTransport>(TransportControl()))
            {
                transport->IsPlaying(viewModel_->IsPlaying());
            }
        }
        if (SeekBarControl())
        {
            if (auto seekBar = winrt::get_self<SeekBar>(SeekBarControl()))
            {
                seekBar->DurationSeconds(viewModel_->DurationSeconds());
                seekBar->PositionSeconds(viewModel_->PositionSeconds());
            }
        }
    }
}
