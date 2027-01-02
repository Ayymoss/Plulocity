// Plulocity agent for Modern Warfare 3 multiplayer servers.
#include "console.h"
#include "quit.h"
#include "scripts.h"
#include "own_rcon.h"
#include "startup.h"

namespace console {
// Plutonium prints by itself here, where nothing of ours can read it: see own_rcon.h.
void begin() {}
void execute(const char* command) { engine::call<void>(0x546440, 0, 0, command); }
void end() {}
}  // namespace console

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_own_rcon();
        offer_log();
        needs(engine::hook_typed([](int slot) { return is_repeated(slot) || take_command_from_say(slot); }), "typed commands", "plulocity: players cannot type proxy commands in the chat");
        needs(engine::hook_sending(correct_confirmed), "sending");
        offer_scripts();
        offer_quiet_quit(engine::where::quit_call, engine::where::goodbye_call);
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
