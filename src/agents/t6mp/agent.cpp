// Plulocity agent for Black Ops II multiplayer servers.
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
        if (!engine::hook_typed(is_repeated)) i->log()->warn("plulocity: what someone typed just before a crash may run again");
        offer_scripts();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
