// Plulocity agent for Black Ops multiplayer servers.
#include "console.h"
#include "listing.h"
#include "quit.h"
#include "scripts.h"
#include "side_door.h"
#include "startup.h"

// The engine's own redirect, as Plutonium's RCON uses it: a buffer, its size, and who gets it when it is full and at the end.
namespace console {
char buffer[2032];
void __cdecl flush(char* text) { output += text; }
void begin() { engine::call<void>(0x652080, buffer, static_cast<int>(sizeof buffer), &flush); }
void execute(const char* command) { engine::call<void>(0x65EFD0, 0, 0, command); }
void end() { engine::call<void>(0x653020); }
}  // namespace console

namespace {

// What clients wrap their packets with once the online server has greeted them.
reply session(const request&) {
    const auto* id = engine::session_id();
    // Without one, no client finds the server, however well it runs and is listed.
    if (std::all_of(id, id + 8, [](std::uint8_t b) { return !b; })) return fail("the game's online service has given it no session. It refuses a server with 24 slots, and takes one with 18");
    return {true, "", {id, id + 8}};
}

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        runs_commands_elsewhere = true;
        if (!start(i)) return;
        offer_console();
        offer_log();
        needs(engine::hook_typed(is_repeated), "typed commands", "plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        offer_quiet_quit(engine::address::quit_call, engine::address::goodbye_call);
        if (std::string(GetCommandLineA()).find("-lan") != std::string::npos) {
            // Only the one server of a network that is logged in needs these. Whoever tries a new build has others, so they look too.
            listing::place unused{};
            const char* const mismatch = listing::find_place(unused);
            needs(!mismatch, std::string(listing_entry) + " (" + (mismatch ? mismatch : "") + ")");
            needs(side_door::is_there(), side_door::what);
            return;
        }
        requests["session"] = session;
        offer_listing();
        if (!needs(side_door::is_there(), side_door::what) || !side_door::open(std::atoi(env("PLULOCITY_AGENT_PORT").c_str()))) return i->log()->error("plulocity: players cannot come in through the proxy on this server");
        engine::address_mark = side_door::mark;
        i->log()->info("plulocity: this server is online, and takes players from the proxy");
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
