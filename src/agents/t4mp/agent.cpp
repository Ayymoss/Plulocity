// Plulocity agent for World at War multiplayer servers.
#include "console.h"
#include "quit.h"
#include "scripts.h"
#include "startup.h"

namespace console {
// The engine has no function left to begin a redirect with, only what it looks at when it prints.
constexpr std::uint32_t to = 0x228A520, size = 0x2269314, flushed_by = 0x2269370;
char buffer[2032];
void __cdecl flush(char* text) { output += text; }
void begin() { *buffer = 0; memory<char*>(to) = buffer; memory<int>(size) = sizeof buffer; memory<void(__cdecl*)(char*)>(flushed_by) = &flush; }
void execute(const char* command) { reinterpret_cast<void(__cdecl*)(int, int, const char*)>(0x55C580)(0, 0, command); }
void end() {
    if (memory<void*>(flushed_by)) flush(buffer);
    *buffer = 0;
    memory<char*>(to) = nullptr; memory<int>(size) = 0; memory<void*>(flushed_by) = nullptr;
}
}  // namespace console

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_log();
        needs(engine::hook_typed(is_repeated), "typed commands", "plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        offer_quiet_quit(engine::address::quit_call, engine::address::goodbye_call);
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
