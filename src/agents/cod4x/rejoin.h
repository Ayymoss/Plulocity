// Players who are moved to a server with another mod. A client can only take one on when it joins: if it changes under a
// client that stays connected, as in a move, that hangs while it loads the map. It also does if it joins from inside a game,
// so it has to be back in its menu first.
//
// No message says so. But clients have a setting with what to do when they get into a map, "activeAction", which they empty
// before they do it. So it is set to leave and join again, and they are told to load the map that they are on once more. They
// then log in at the address they joined, which is the proxy's, and it takes them to the other server.
#pragma once
#include "handover.h"

namespace {

// Clients count a wait down twice in each frame. So this is a second at 125 frames per second, and 4 at 30.
constexpr char leave_and_join[] = "disconnect; wait 250; reconnect";

struct leaving { int command; std::uint32_t heard_at; };
leaving those_who_leave[64];

// Asked again until it is done, as the setting has to be there before the map: a client forgets what it has not come to yet.
reply have_rejoin(const request& r) {
    using namespace engine;
    constexpr std::uint32_t until_done = 300;  // a client confirms a command when it comes, and follows it with the next frame
    auto* c = find_client(r.arg, cs_connected);
    if (!c) return fail("no such client");
    const int slot = slot_of(c);
    auto& l = those_who_leave[slot];
    if (arrivals[slot].pending || field<int>(c, cl::state) != cs_active) return fail("client is still loading");
    if (!l.command) {
        SV_SendServerCommandNoLoss(c, "%c activeAction \"%s\"", 'v', leave_and_join);
        l = {field<int>(c, cl::reliable_sequence), 0};
    }
    if (field<int>(c, cl::reliable_acknowledge) < l.command) return fail("not yet");
    if (!l.heard_at) l.heard_at = milliseconds();
    if (milliseconds() - l.heard_at < until_done) return fail("not yet");
    l = {};
    // As if they came from elsewhere, but they stay in the game: they are gone as soon as they have loaded.
    arrivals_told[slot] = {};
    arrivals[slot] = {true, 0, time(), time(), time(), server_id(), server_id(), false, 0, false};
    return {true, "", {}};
}

void offer_rejoin() {
    requests["rejoin"] = have_rejoin;
    on_vacant.push_back([](int slot) { those_who_leave[slot] = {}; });
}

}  // namespace
