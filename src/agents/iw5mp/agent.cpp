// Plulocity agent for Modern Warfare 3 multiplayer servers.
#include "console.h"
#include "log.h"
#include "scripts.h"
#include "startup.h"

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_log();
        if (!engine::hook_typed([](int slot) { return is_repeated(slot) || take_command_from_say(slot); })) i->log()->warn("plulocity: players cannot type proxy commands in the chat");
        offer_scripts();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
