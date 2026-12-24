// Who is on, where they really connect from, and how the match is going.
#pragma once
#include "common.h"
#include "handover.h"

namespace {

// ---- real addresses ----
//
// Everyone reaches this server through the proxy, so the engine only knows the proxy's
// address. Admin tools read players' addresses from "status", so that prints the real ones.

const char* __cdecl status_address(t4::netadr address) {
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) && real_address[i][0] && !std::memcmp(&t4::chan(c).remote, &address, sizeof address))
            return real_address[i];
    }
    return t4::address_text(address);
}

reply status() {
    char line[256];
    std::snprintf(line, sizeof line, "%s %s server_id=%02x time=%d", t4::map_name(), t4::gametype(), t4::server_id(), t4::time());
    std::string text = line;
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        const int state = t4::field<int>(c, t4::cl::state);
        if (!state) continue;
        const auto& n = t4::chan(c);
        std::snprintf(line, sizeof line, " | slot=%d state=%d qport=%d out=%d in=%d client_server_id=%02x reliable=%d/%d fragments=%d arriving=%d",
                      i, state, n.qport, n.outgoing_sequence, n.incoming_sequence, t4::field<int>(c, t4::cl::server_id),
                      t4::field<int>(c, t4::cl::reliable_sequence), t4::field<int>(c, t4::cl::reliable_acknowledge), n.unsent_fragments, arrivals[i].pending);
        text += line;
    }
    return {true, text, {}};
}

// ---- matches ----

int match_number;
bool match_over;

// Notices matches starting and ending. The engine counts maps in the top half of its map id;
// rounds only change the bottom half.
void watch_match() {
    static int last_map = -1;
    if (!t4::running()) return;
    if (const int map = t4::server_id() >> 4; map != last_map) {
        last_map = map;
        ++match_number;
        match_over = false;
    }
    if (match_over) return;
    int playing = 0, finished = 0;
    for (int i = 0; i < t4::max_clients(); ++i) {
        if (t4::field<int>(t4::client(i), t4::cl::state) != t4::cs_active) continue;
        ++playing;
        finished += t4::in_intermission(i);
    }
    match_over = finished * 2 > playing;
}

// ---- roster ----

// Text: "<slots> <start stamp> <map> <game type> <match number> <1 if the match is over> <free slots> <bots>".
// Everyone in the game: one per line:
// "<id> <ping> <connection id> <1 if emulated> <score> <1 if not here yet> <real address or -> <name>"
reply roster() {
    int free = 0, bots = 0;
    for (int i = 0; i < t4::max_clients(); ++i) {
        const int state = t4::field<int>(t4::client(i), t4::cl::state);
        free += state == t4::cs_free;
        bots += state >= t4::cs_connected && t4::field<int>(t4::client(i), t4::cl::is_bot);
    }
    reply r{true, std::to_string(t4::max_clients()) + " " + std::to_string(started_at) + " " + t4::map_name() + " " + t4::gametype() + " " + std::to_string(match_number) + " " + (match_over ? "1" : "0") + " " + std::to_string(free) + " " + std::to_string(bots), {}};
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) < t4::cs_connected || t4::field<int>(c, t4::cl::is_bot)) continue;
        // No ping has been measured until the first exchanges are done.
        const int ping = t4::field<int>(c, t4::cl::ping);
        char numbers[120];
        std::snprintf(numbers, sizeof numbers, "%d %d %d %d %d %d %s ", t4::field<int>(c, t4::cl::guid), ping < 0 || ping > 999 ? 0 : ping, t4::chan(c).qport, synthetic[i], t4::score(i),
                      arrivals[i].pending, real_address[i][0] ? real_address[i] : "-");
        const auto line = std::string(numbers) + reinterpret_cast<const char*>(c + t4::cl::name) + "\n";
        r.payload.insert(r.payload.end(), line.begin(), line.end());
    }
    return r;
}

}  // namespace
