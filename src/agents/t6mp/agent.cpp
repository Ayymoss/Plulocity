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
        offer_scripts();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
