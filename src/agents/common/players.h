// Who is on, where they really connect from, and how the match is going.
#pragma once
#include "common.h"
#include "handover.h"

namespace {

// ---- real addresses ----
//
// Everyone reaches this server through the proxy, so the engine only knows the proxy's
// address. Admin tools read players' addresses from "status", so that prints the real ones.

const char* __cdecl status_address(engine::netadr address) {
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) && real_address[i][0] && !std::memcmp(&engine::chan(c).remote, &address, sizeof address))
            return real_address[i];
    }
    return engine::address_text(address);
}

reply status(const request&) {
    char line[256];
    std::snprintf(line, sizeof line, "%s %s server_id=%02x time=%d", engine::map_name(), engine::gametype(), engine::server_id(), engine::time());
    std::string text = line;
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        const int state = engine::field<int>(c, engine::cl::state);
        if (!state) continue;
        const auto& n = engine::chan(c);
        std::snprintf(line, sizeof line, " | slot=%d state=%d qport=%lld out=%d in=%d client_server_id=%02x reliable=%d/%d fragments=%d arriving=%d",
                      i, state, static_cast<long long>(engine::connection_id(c)), n.outgoing_sequence, n.incoming_sequence, engine::field<int>(c, engine::cl::server_id),
                      engine::field<int>(c, engine::cl::reliable_sequence), engine::field<int>(c, engine::cl::reliable_acknowledge), n.unsent_fragments, arrivals[i].pending);
        text += line;
    }
    return {true, text, {}};
}

// ---- matches ----

int match_number;
bool match_over;
bool took_part[64];  // some games also show the final scoreboard's view to those who have yet to pick a team

// Notices matches starting and ending. The engine's map id counts maps in one part and
// rounds in another.
void watch_match() {
    static int last_map = -1;
    if (!engine::running()) return;
    if (const int map = engine::maps_played(); map != last_map) {
        last_map = map;
        ++match_number;
        match_over = false;
        std::fill(std::begin(took_part), std::end(took_part), false);
    }
    if (match_over) return;
    int playing = 0, finished = 0;
    for (int i = 0; i < engine::max_clients(); ++i) {
        if (engine::field<int>(engine::client(i), engine::cl::state) != engine::cs_active) continue;
        const bool watching = engine::in_intermission(i);
        took_part[i] |= !watching;
        playing += took_part[i];
        finished += took_part[i] && watching;
    }
    match_over = finished * 2 > playing;
}

// ---- roster ----

// Text: "<slots> <start stamp> <map> <game type> <match number> <1 if the match is over> <free slots> <bots> <server number>".
// Everyone in the game: one per line:
// "<id, or - if not known yet> <ping> <connection id> <1 if emulated> <score> <1 if not here yet> <real address or -> <name>"
int own_number() { return std::atoi(env("PLULOCITY_SERVER_NUMBER").c_str()) & 15; }

reply roster(const request& asked) {
    int free = 0, bots = 0;
    for (int i = 0; i < engine::max_clients(); ++i) {
        const int state = engine::field<int>(engine::client(i), engine::cl::state);
        free += is_open(i);
        bots += state >= engine::cs_connected && engine::is_bot(engine::client(i));
    }
    reply r{true, std::to_string(engine::max_clients()) + " " + std::to_string(started_at) + " " + engine::map_name() + " " + engine::gametype() + " " + std::to_string(match_number) + " " + (match_over ? "1" : "0") + " " + std::to_string(free) + " " + std::to_string(bots) + " " + std::to_string(own_number()) + " " + asked.from + more_about_level(), {}};
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) < engine::cs_connected || !engine::is_person(c)) continue;
        // No ping has been measured until the first exchanges are done.
        const int ping = engine::field<int>(c, engine::cl::ping);
        char numbers[160];
        std::snprintf(numbers, sizeof numbers, "%.40s %d %lld %d %d %d %.31s ", engine::player_id(c).c_str(), ping < 0 || ping > 999 ? 0 : ping, static_cast<long long>(engine::connection_id(c)), synthetic[i], engine::score(i),
                      arrivals[i].pending, real_address[i][0] ? real_address[i] : "-");
        const auto line = std::string(numbers) + one_line(reinterpret_cast<const char*>(c + engine::cl::name)) + "\n";  // people choose their names
        r.payload.insert(r.payload.end(), line.begin(), line.end());
    }
    return r;
}

// ---- acting on players ----

// Engine text commands cannot carry these.
std::string plain(const std::vector<std::uint8_t>& text) {
    std::string out(text.begin(), text.end());
    for (auto& ch : out) if (ch == '"' || ch < ' ') ch = ' ';
    return out.substr(0, 200);
}

reply kick(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return fail("no such client");
    engine::drop_client(c, plain(r.payload).c_str());
    return {true, "", {}};
}

reply tell(const request& r) {
    auto* c = find_client(r.arg, engine::cs_active);
    if (!c) return fail("no such client");
    engine::print(c, plain(r.payload));
    return {true, "", {}};
}

// "<connection id>,<ip>:<port>"
reply set_address(const request& r) {
    const auto comma = r.arg.find(',');
    auto* c = find_client(r.arg.substr(0, comma), engine::cs_connected);
    if (!c || comma == std::string::npos) return fail("no such client");
    std::snprintf(real_address[engine::slot_of(c)], sizeof real_address[0], "%s", r.arg.c_str() + comma + 1);
    return {true, "", {}};
}

void offer_players() {
    on_vacant.push_back([](int slot) { took_part[slot] = false; });
    requests["status"] = status;
    requests["roster"] = roster;
    requests["kick"] = kick;
    requests["tell"] = tell;
    requests["address"] = set_address;
    if (!engine::hook_status_addresses(status_address)) host->log()->warn("plulocity: status will show the proxy's address");
}

}  // namespace
