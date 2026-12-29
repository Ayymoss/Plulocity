// Players who are moved to a server that their client can only take on by joining it: see where each game includes this. Its
// adapter has set_client_setting(c, name, value), which must arrive, and expect_map(c).
//
// No message has a client leave and come back. But they have a setting with what to do when they get into a map,
// "activeAction", which they empty before they do it. So it is set to that, and they are told to load the map that they are on
// once more. They then log in at the address they joined, which is the proxy's, and it takes them to the other server.
#pragma once
#include "handover.h"

namespace {

// Clients count a wait down once or twice in each frame. So this is a second or two at 125 frames per second.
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
        set_client_setting(c, "activeAction", leave_and_join);
        l = {field<int>(c, cl::reliable_sequence), 0};
    }
    if (field<int>(c, cl::reliable_acknowledge) < l.command) return fail("not yet");
    if (!l.heard_at) l.heard_at = milliseconds();
    if (milliseconds() - l.heard_at < until_done) return fail("not yet");
    l = {};
    // As if they came from elsewhere, but they stay in the game: they are gone as soon as they have loaded. The proxy tells
    // them of the map first, as if it had just started.
    expect_map(c);
    arrivals[slot] = {true, 0, time(), time(), time(), server_id(), server_id(), true, milliseconds(), false};
    return {true, level(), {}};
}

void offer_rejoin() {
    requests["rejoin"] = have_rejoin;
    on_vacant.push_back([](int slot) { those_who_leave[slot] = {}; });
}

}  // namespace
