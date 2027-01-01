// Plulocity agent for Black Ops II multiplayer servers.
#include "console.h"
#include "quit.h"
#include "scripts.h"
#include "startup.h"

// The engine's own redirect, as Plutonium's RCON uses it: a buffer, its size, and who gets it when it is full and at the end.
namespace console {
char buffer[2032];
void __cdecl flush(char* text) { output += text; }
void begin() { engine::call<void>(0x6B0E10, buffer, static_cast<int>(sizeof buffer), &flush); }
void execute(const char* command) { engine::call<void>(0x483040, 0, 0, command); }
void end() { engine::call<void>(0x598770); }
}  // namespace console

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        runs_commands_elsewhere = true;
        if (!start(i)) return;
        offer_console();
        offer_log();
        needs(engine::hook_typed(is_repeated), "typed commands", "plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        offer_quiet_quit(engine::where::quit_call, engine::where::goodbye_call);
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
