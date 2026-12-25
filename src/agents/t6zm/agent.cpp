// Plulocity agent for Black Ops II zombies servers.
#include "console.h"
#include "listing.h"
#include "scripts.h"
#include "startup.h"

namespace {

// Which part of the map, and the kind of game: Town and Farm are one map. Clients load the wrong
// place without it.
std::string start_location() {
    using namespace engine;
    return " " + std::to_string(call<int>(where::dvar_integer, call<dvar*>(where::dvar_find, "ui_zm_gamemodegroup"))) + " " + dvar_text("ui_zm_mapstartlocation");
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        more_about_level = start_location;
        offer_console();
        offer_scripts();
        if (!env("PLULOCITY_LISTING").empty()) offer_listing();
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
