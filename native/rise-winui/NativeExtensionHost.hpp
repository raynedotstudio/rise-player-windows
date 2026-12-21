#pragma once

// Hosts one native extension (a library exporting rise_extension_entry; see native/rise-extension)
// for the C++/WinRT shell. The shell supplies the player side as callbacks; this class owns the
// library, the C tables and the bookkeeping for invocations in flight. Payloads are JSON text.
//
// Threading: the extension may call back from any thread, so callbacks must be thread-safe (the
// shell typically posts them to its dispatcher). Invoke, Publish and Reply may be called from any thread.

#include "rise_extension.h"

#include <windows.h>

#include <atomic>
#include <cstdint>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <utility>

namespace Rise::Native
{
    class NativeExtensionHost final
    {
    public:
        using Payload = std::optional<std::string>;

        // The player side of the ABI.
        struct Callbacks
        {
            std::function<void(const std::string& name, const Payload& payload)> Raise;
            std::function<void(const std::string& name)> Subscribe;
            std::function<void(const std::string& name)> Handle;
            // Answer later with Reply(token, ...).
            std::function<void(const std::string& name, const Payload& payload, uint64_t token)> Request;
            std::function<void(const std::string& itemJson)> AddMenuItem;
        };

        NativeExtensionHost() = default;
        NativeExtensionHost(const NativeExtensionHost&) = delete;
        NativeExtensionHost& operator=(const NativeExtensionHost&) = delete;

        ~NativeExtensionHost()
        {
            if (instance_ && api_ && api_->destroy) api_->destroy(instance_);
            // The library stays loaded: code it started (threads, callbacks) may still be running.
        }

        // Loads the library and creates the extension. Returns false, with Error() set, when it cannot start.
        bool Load(const std::wstring& libraryPath, const std::string& dataFolderUtf8, Callbacks callbacks)
        {
            callbacks_ = std::move(callbacks);
            dataFolder_ = dataFolderUtf8;
            library_ = ::LoadLibraryExW(libraryPath.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
            if (!library_) return Fail("The extension library could not be loaded.");
            const auto entry = reinterpret_cast<const RiseExtensionApi* (*)()>(::GetProcAddress(library_, "rise_extension_entry"));
            if (!entry) return Fail("The library does not export rise_extension_entry.");
            api_ = entry();
            if (!api_ || api_->abi_version != RISE_EXTENSION_ABI_VERSION) return Fail("The extension was built for a different ABI version.");
            if (!api_->create || !api_->invoke || !api_->on_event || !api_->on_reply || !api_->destroy) return Fail("The extension's entry table is incomplete.");

            table_.abi_version = RISE_EXTENSION_ABI_VERSION;
            table_.context = this;
            table_.data_folder = dataFolder_.c_str();
            table_.raise = &OnRaise;
            table_.subscribe = &OnSubscribe;
            table_.handle = &OnHandle;
            table_.request = &OnRequest;
            table_.add_menu_item = &OnAddMenuItem;
            table_.complete = &OnComplete;

            instance_ = api_->create(&table_);
            return instance_ ? true : Fail("The extension refused to start.");
        }

        [[nodiscard]] const std::string& Error() const noexcept { return error_; }

        // Sends a request the extension declared; done runs (on the extension's thread) with its result.
        void Invoke(const std::string& name, const Payload& payload, std::function<void(Payload)> done)
        {
            const auto token = nextToken_.fetch_add(1);
            {
                std::lock_guard lock(mutex_);
                pending_.emplace(token, std::move(done));
            }
            api_->invoke(instance_, name.c_str(), payload ? payload->c_str() : nullptr, token);
        }

        // Delivers a player event the extension subscribed to.
        void Publish(const std::string& name, const Payload& payload) const
        {
            api_->on_event(instance_, name.c_str(), payload ? payload->c_str() : nullptr);
        }

        // Answers the extension's Request(token).
        void Reply(uint64_t token, const Payload& result) const
        {
            api_->on_reply(instance_, token, result ? result->c_str() : nullptr);
        }

    private:
        static NativeExtensionHost& Self(void* context) noexcept { return *static_cast<NativeExtensionHost*>(context); }

        static Payload Text(const char* text) { return text ? Payload(text) : std::nullopt; }

        // Exceptions must never unwind into the extension.
        template <typename F>
        static void Guard(F&& f) noexcept
        {
            try { f(); }
            catch (...) {}
        }

        static void OnRaise(void* context, const char* name, const char* payload) noexcept
        {
            Guard([&] { if (auto& f = Self(context).callbacks_.Raise) f(name, Text(payload)); });
        }

        static void OnSubscribe(void* context, const char* name) noexcept
        {
            Guard([&] { if (auto& f = Self(context).callbacks_.Subscribe) f(name); });
        }

        static void OnHandle(void* context, const char* name) noexcept
        {
            Guard([&] { if (auto& f = Self(context).callbacks_.Handle) f(name); });
        }

        static void OnRequest(void* context, const char* name, const char* payload, uint64_t token) noexcept
        {
            Guard([&] { if (auto& f = Self(context).callbacks_.Request) f(name, Text(payload), token); });
        }

        static void OnAddMenuItem(void* context, const char* item) noexcept
        {
            Guard([&] { if (auto& f = Self(context).callbacks_.AddMenuItem) f(item); });
        }

        static void OnComplete(void* context, uint64_t token, const char* result) noexcept
        {
            Guard([&]
            {
                auto& self = Self(context);
                std::function<void(Payload)> done;
                {
                    std::lock_guard lock(self.mutex_);
                    const auto found = self.pending_.find(token);
                    if (found == self.pending_.end()) return;
                    done = std::move(found->second);
                    self.pending_.erase(found);
                }
                if (done) done(Text(result));
            });
        }

        bool Fail(std::string message)
        {
            error_ = std::move(message);
            return false;
        }

        Callbacks callbacks_;
        std::string dataFolder_;
        std::string error_;
        HMODULE library_ = nullptr;
        const RiseExtensionApi* api_ = nullptr;
        RiseExtensionHost table_{};
        void* instance_ = nullptr;
        std::mutex mutex_;
        std::map<uint64_t, std::function<void(Payload)>> pending_;
        std::atomic<uint64_t> nextToken_{ 1 };
    };
}
