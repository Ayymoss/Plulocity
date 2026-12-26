// Plulocity agent for Black Ops multiplayer servers.
#include "console.h"
#include "listing.h"
#include "scripts.h"
#include "side_door.h"
#include "startup.h"

namespace {

// What clients wrap their packets with once the online server has greeted them.
reply session(const request&) {
    const auto* id = engine::session_id();
    return {true, "", {id, id + 8}};
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        offer_console();
        offer_scripts();
        if (std::string(GetCommandLineA()).find("-lan") != std::string::npos) return;
        requests["session"] = session;
        offer_listing();
        if (!side_door::open(std::atoi(env("PLULOCITY_AGENT_PORT").c_str()))) return i->log()->error("plulocity: players cannot come in through the proxy on this server");
        engine::address_mark = side_door::mark;
        i->log()->info("plulocity: this server is online, and takes players from the proxy");
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
