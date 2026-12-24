// Plulocity agent for World at War multiplayer servers.
#include "console.h"
#include "listing.h"
#include "scripts.h"
#include "startup.h"

namespace {

// The network's slots, then lines: map text, mode text (either may be empty, to leave the
// server's own), then "<id> <ping> <name>" per player.
reply set_listing(const request& r) {
    const auto& [command, slots, payload] = r;
    if (!listing::original) return fail("listing is not enabled on this server");
    std::vector<std::string> lines;
    const std::string text(payload.begin(), payload.end());
    for (std::size_t at = 0, end; (end = text.find('\n', at)) != std::string::npos; at = end + 1) lines.push_back(text.substr(at, end - at));
    if (lines.size() < 2) return fail("malformed listing");

    std::vector<listing::player> players;
    for (std::size_t i = 2; i < lines.size(); ++i) {
        listing::player p{};
        int name = 0;
        if (std::sscanf(lines[i].c_str(), "%d %d %n", &p.id, &p.ping, &name) != 2 || !name) return fail("malformed player");
        p.name = lines[i].substr(name);
        players.push_back(std::move(p));
    }
    std::lock_guard guard(listing::lock);
    listing::players = std::move(players);
    listing::map = lines[0].substr(0, 64);
    listing::mode = lines[1].substr(0, 64);
    listing::slots = std::min(std::max(std::atoi(slots.c_str()), 0), 32767);
    listing::updated_at = GetTickCount();
    return {true, "reported " + std::to_string(listing::reports) + " times", {}};
}

void offer_listing() {
    requests["listing"] = set_listing;
    listing::debug_file = env("PLULOCITY_LISTING_DEBUG_FILE");
    if (const char* mismatch = listing::install())
        host->log()->warn((std::string("plulocity: this Plutonium version is not known (") + mismatch + "), so the listing is left as it is").c_str());
    else host->log()->info("plulocity: listing for the whole network");
}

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
