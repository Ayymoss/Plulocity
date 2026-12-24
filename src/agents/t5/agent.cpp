// Plulocity agent for Black Ops multiplayer servers.
#include "console.h"
#include "listing.h"
#include "scripts.h"
#include "startup.h"

namespace {

// For the listed server, which greets the clients.
reply session(const request&) {
    const auto* id = engine::session_id();
    return {true, "", {id, id + 8}};
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_scripts();
        requests["session"] = session;
        if (!env("PLULOCITY_LISTING").empty()) offer_listing();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
