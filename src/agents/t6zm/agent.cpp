// Plulocity agent for Black Ops II zombies servers.
#include "console.h"
#include "quit.h"
#include "scripts.h"
#include "startup.h"

// The engine's own redirect, as Plutonium's RCON uses it: a buffer, its size, and who gets it when it is full and at the end.
namespace console {
char buffer[2032];
void __cdecl flush(char* text) { output += text; }
void begin() { engine::call<void>(0x4E6110, buffer, static_cast<int>(sizeof buffer), &flush); }
void execute(const char* command) { engine::call<void>(0x468830, 0, 0, command); }
void end() { engine::call<void>(0x5B93A0); }
}  // namespace console

namespace {

// Which part of the map, and the kind of game: Town and Farm are one map. Clients load the wrong
// place without it.
std::string start_location() {
    using namespace engine;
    return " " + std::to_string(call<int>(where::dvar_integer, call<dvar*>(where::dvar_find, "ui_zm_gamemodegroup"))) + " " + dvar_text("ui_zm_mapstartlocation");
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        runs_commands_elsewhere = true;
        if (!start(i)) return;
        more_about_level = start_location;
        round_now = [] { return engine::at<int>(engine::where::rounds_played); };
        offer_console();
        offer_log();
        needs(engine::hook_typed(is_repeated), "typed commands", "plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        offer_quiet_quit(engine::where::quit_call, engine::where::goodbye_call);
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
