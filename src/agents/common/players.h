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
    static int last_map = -1, last_id = -1;
    if (!engine::running()) return;
    if (const int id = engine::server_id(); id != last_id) {
        last_id = id;
        for (const auto forget : on_scripts_anew) forget();
    }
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

// ---- acting on players ----

// Engine text commands cannot carry these.
std::string plain(std::string_view text) {
    std::string out(text);
    for (auto& ch : out) if (ch == '"' || static_cast<unsigned char>(ch) < ' ') ch = ' ';
    return out.substr(0, 900);
}
std::string plain(const std::vector<std::uint8_t>& text) { return plain(std::string_view(reinterpret_cast<const char*>(text.data()), text.size())); }

reply kick(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return fail("no such client");
    engine::drop_client(c, plain(r.payload).c_str());
    return {true, "", {}};
}

// Chat only shows once someone has loaded the map, so what they are told before that waits.
constexpr std::size_t most_held = 16;
std::deque<std::string> held_texts[64];

reply tell_client(std::uint8_t* c, const std::string& text) {
    auto& held = held_texts[engine::slot_of(c)];
    if (engine::field<int>(c, engine::cl::state) == engine::cs_active && held.empty()) engine::print(c, text);
    else if (held.size() < most_held) held.push_back(text);
    else return fail("they have been told too much while they load");
    return {true, "", {}};
}

void show_held_texts() {
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto& texts = held_texts[i];
        if (texts.empty() || engine::field<int>(engine::client(i), engine::cl::state) != engine::cs_active) continue;
        for (const auto& text : texts) engine::print(engine::client(i), text);
        texts.clear();
    }
}

reply tell(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    return c ? tell_client(c, plain(r.payload)) : fail("no such client");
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
    on_vacant.push_back([](int slot) { took_part[slot] = false; held_texts[slot].clear(); });
    requests["status"] = status;
    requests["kick"] = kick;
    requests["tell"] = tell;
    requests["address"] = set_address;
    if (!engine::hook_status_addresses(status_address)) host->log()->warn("plulocity: status will show the proxy's address");
}

}  // namespace
