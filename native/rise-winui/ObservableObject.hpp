#pragma once

// Lightweight C++/WinRT MVVM primitives (replaces CommunityToolkit.Mvvm in native C++).

#include <functional>
#include <type_traits>
#include <utility>

#if __has_include(<winrt/Microsoft.UI.Xaml.Data.h>)
#include <winrt/Microsoft.UI.Xaml.Data.h>
#include <winrt/Microsoft.UI.Xaml.Input.h>
#define RISE_HAS_WINRT_MVVM 1
#else
#define RISE_HAS_WINRT_MVVM 0
#endif

namespace Rise::UI::Mvvm
{
#if RISE_HAS_WINRT_MVVM
    template <typename TDerived>
    struct ObservableObject
    {
        winrt::event_token PropertyChanged(winrt::Microsoft::UI::Xaml::Data::PropertyChangedEventHandler const& handler)
        {
            return propertyChanged_.add(handler);
        }

        void PropertyChanged(winrt::event_token const& token) noexcept
        {
            propertyChanged_.remove(token);
        }

    protected:
        void RaisePropertyChanged(winrt::hstring const& propertyName)
        {
            winrt::Windows::Foundation::IInspectable sender{ nullptr };
            if constexpr (std::is_convertible_v<TDerived const&, winrt::Windows::Foundation::IInspectable>)
            {
                sender = *static_cast<TDerived*>(this);
            }
            propertyChanged_(sender,
                winrt::Microsoft::UI::Xaml::Data::PropertyChangedEventArgs{ propertyName });
        }

        template <typename TField, typename TValue>
        bool SetProperty(TField& field, TValue&& value, winrt::hstring const& propertyName)
        {
            if (field == value)
            {
                return false;
            }
            field = std::forward<TValue>(value);
            RaisePropertyChanged(propertyName);
            return true;
        }

    private:
        winrt::event<winrt::Microsoft::UI::Xaml::Data::PropertyChangedEventHandler> propertyChanged_;
    };

    struct RelayCommand final : winrt::implements<RelayCommand, winrt::Microsoft::UI::Xaml::Input::ICommand>
    {
        using ExecuteFn = std::function<void(winrt::Windows::Foundation::IInspectable const&)>;
        using CanExecuteFn = std::function<bool(winrt::Windows::Foundation::IInspectable const&)>;

        explicit RelayCommand(ExecuteFn execute, CanExecuteFn canExecute = nullptr)
            : execute_(std::move(execute)), canExecute_(std::move(canExecute))
        {
        }

        winrt::event_token CanExecuteChanged(winrt::Windows::Foundation::EventHandler<winrt::Windows::Foundation::IInspectable> const& handler)
        {
            return canExecuteChanged_.add(handler);
        }

        void CanExecuteChanged(winrt::event_token const& token) noexcept
        {
            canExecuteChanged_.remove(token);
        }

        bool CanExecute(winrt::Windows::Foundation::IInspectable const& parameter) const
        {
            return !canExecute_ || canExecute_(parameter);
        }

        void Execute(winrt::Windows::Foundation::IInspectable const& parameter) const
        {
            if (execute_ && CanExecute(parameter))
            {
                execute_(parameter);
            }
        }

        void NotifyCanExecuteChanged()
        {
            canExecuteChanged_(*this, nullptr);
        }

    private:
        ExecuteFn execute_;
        CanExecuteFn canExecute_;
        winrt::event<winrt::Windows::Foundation::EventHandler<winrt::Windows::Foundation::IInspectable>> canExecuteChanged_;
    };
#endif
}
