// Plulocity agent for Modern Warfare 3 multiplayer servers.
#include "console.h"
#include "listing.h"
#include "scripts.h"
#include "startup.h"

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_scripts();
        if (!env("PLULOCITY_LISTING").empty()) offer_listing();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
