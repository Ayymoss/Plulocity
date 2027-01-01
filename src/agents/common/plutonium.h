// Plutonium plugin SDK v1 binary interface, restated for MinGW.
// The official headers use virtual destructors: MSVC gives those one vtable slot,
// GCC two, so they cannot be used here. Slot order must match plutonium_sdk.hpp.
#pragma once
#include <cstdint>

namespace pluto {

// Where the scheduler calls back. The second is the main one too in games whose server has none of its own.
constexpr unsigned main_thread = 0, server_thread = 1;

struct scheduler {
    virtual void delay(void(__cdecl* callback)(), unsigned ms, unsigned thread) = 0;
    virtual void every(bool(__cdecl* callback)(), unsigned ms, unsigned thread) = 0;
    virtual void on_frame(void(__cdecl* callback)(), unsigned thread) = 0;
    virtual void once(void(__cdecl* callback)(), unsigned thread) = 0;
};

struct logging {
    virtual void info(const char* message) = 0;
    virtual void warn(const char* message) = 0;
    virtual void error(const char* message) = 0;
};

struct client_command {
    virtual void add(const char* name, void(__cdecl* callback)(int client_num)) = 0;
};

// Who a script method was called on.
struct entref { std::uint16_t number, kind; };

struct gsc {
    virtual void add_method(const char* name, void(__cdecl* callback)(entref)) = 0;
    virtual void add_function(const char* name, void(__cdecl* callback)()) = 0;
};

struct iinterface {
    virtual void destroy(unsigned flags) = 0;
    virtual void* callbacks() = 0;
    virtual client_command* commands() = 0;
    virtual pluto::gsc* gsc() = 0;
    virtual logging* log() = 0;
    virtual scheduler* schedule() = 0;
};

enum class game : int { iw5, t4, t5, t6 };

struct plugin {
    virtual void destroy(unsigned flags) = 0;
    virtual std::uint32_t version() = 0;
    virtual const char* name() = 0;
    virtual bool supports(game g) = 0;
    virtual void on_startup(iinterface* host, game g) = 0;
    virtual void on_shutdown() = 0;
};

}  // namespace pluto
