// What the shared code asks of Plutonium, for servers that do not run on it. The game's agent.cpp
// defines NOT_PLUTONIUM, derives a host from this, and calls what is kept here when it is time.
#pragma once
#include "common.h"

namespace {

void (*each_frame)();                           // to be called in every frame of the server
std::map<std::string, void (*)(int slot)> typed;  // by console command, when a player types it

struct own_scheduler final : pluto::scheduler {
    void delay(void (*)(), unsigned, unsigned) override {}
    void every(bool (*)(), unsigned, unsigned) override {}
    void on_frame(void (*callback)(), unsigned) override { each_frame = callback; }
    void once(void (*)(), unsigned) override {}
};

struct own_commands final : pluto::client_command {
    void add(const char* name, void (*callback)(int)) override { typed[name] = callback; }
};

// True if it was a command for the proxy.
bool take_typed(int slot) {
    const auto found = typed.find(engine::argv(0));
    if (found == typed.end()) return false;
    found->second(slot);
    return true;
}

template <typename Logging, typename Scripts> struct own_host final : pluto::iinterface {
    own_scheduler frames; own_commands console; Logging logging; Scripts scripts;
    void destroy(unsigned) override {}
    void* callbacks() override { return nullptr; }
    pluto::client_command* commands() override { return &console; }
    pluto::gsc* gsc() override { return &scripts; }
    pluto::logging* log() override { return &logging; }
    pluto::scheduler* schedule() override { return &frames; }
};

}  // namespace
