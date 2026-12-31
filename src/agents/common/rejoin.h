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

// Nobody may keep the setting who does not leave: they would do so at their next map, or on another server altogether.
struct leaving { std::int64_t who; int command; std::uint32_t asked_at, heard_at; bool ready; };
leaving those_who_leave[64];
constexpr std::uint32_t asked_again_within_ms = 1500, announced_within_ms = 10000;

// Asked again until it is done, as the setting has to be there before the map: a client forgets what it has not come to yet.
// Nothing else has changed for them until the proxy has told them of the map. So if it gives up, or gets this too late, they play on.
reply have_rejoin(const request& r) {
    using namespace engine;
    constexpr std::uint32_t until_done = 300;  // a client confirms a command when it comes, and follows it with the next frame
    auto* c = find_client(r.arg, cs_connected);
    if (!c) return no_such_client();
    const int slot = slot_of(c);
    auto& l = those_who_leave[slot];
    if (arrivals[slot].pending || field<int>(c, cl::state) != cs_active) return fail("client is still loading", cause::still_loading);
    const auto who = static_cast<std::int64_t>(connection_id(c));
    if (!l.command || l.who != who) {
        set_client_setting(c, "activeAction", leave_and_join);
        l = {who, field<int>(c, cl::reliable_sequence), 0, 0, false};
    }
    l.asked_at = milliseconds();
    if (field<int>(c, cl::reliable_acknowledge) < l.command) return fail("not yet", cause::not_yet);
    if (!l.heard_at) l.heard_at = milliseconds();
    if (milliseconds() - l.heard_at < until_done) return fail("not yet", cause::not_yet);
    l.ready = true;
    return {true, level(), {}};
}

// As if they came from elsewhere, but they stay in the game: they are gone as soon as they have loaded.
void send_away(std::uint8_t* c) {
    using namespace engine;
    const int slot = slot_of(c);
    auto& l = those_who_leave[slot];
    if (!l.ready || l.who != static_cast<std::int64_t>(connection_id(c))) return;
    l = {};
    expect_map(c);
    arrivals[slot] = {true, 0, time(), time(), time(), server_id(), server_id(), false, 0, false, 0, 0, false};
}

void take_back_settings() {
    using namespace engine;
    for (int i = 0; i < max_clients(); ++i) {
        auto& l = those_who_leave[i];
        const std::uint32_t since = milliseconds() - l.asked_at;
        // Whoever has been told of a map after all has to get it, though they stay then.
        if (!l.command) { if (l.ready && since > announced_within_ms) l = {}; continue; }
        if (since < asked_again_within_ms) continue;
        if (auto* const c = client(i); field<int>(c, cl::state) >= cs_connected && l.who == static_cast<std::int64_t>(connection_id(c))) set_client_setting(c, "activeAction", "");
        l.command = 0;
    }
}

void offer_rejoin() {
    requests["rejoin"] = have_rejoin;
    on_announced = send_away;
    watch_rejoins = take_back_settings;
    on_vacant.push_back([](int slot) { those_who_leave[slot] = {}; });
}

}  // namespace
