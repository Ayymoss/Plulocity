// For the oldest games: whom the makers of the game vouched for, and where. The engine keeps that for each address and port that has
// begun a login, also after they have left, and lets somebody at the same one in as them if the makers do not answer in time.
// Everyone comes from the proxy, where a port that has become free is soon used for somebody else.
#pragma once
#include "common.h"

namespace {

struct known_login { engine::netadr address; std::int32_t challenge, time, asked, first, ping, connected, id; };  // more follows in some games
struct known_asker { std::int32_t challenge; std::uint8_t ip[4]; };
constexpr int most_logins = 1024;
known_asker askers[most_logins];

known_login& login_at(int i) { return memory<known_login>(engine::address::challenges + i * engine::address::challenge_size); }
bool is_same(const engine::netadr& a, const engine::netadr& b) { return a.type == b.type && !std::memcmp(a.ip, b.ip, sizeof a.ip) && a.port == b.port; }

// Before the engine looks for a login of theirs: whatever is there from somebody else is no longer found.
void forget_others(const engine::netadr& from, const std::uint8_t* ip) {
    for (int i = 0; i < most_logins; ++i) {
        auto& known = login_at(i);
        if (known.connected || !is_same(known.address, from) || (askers[i].challenge == known.challenge && !std::memcmp(askers[i].ip, ip, sizeof askers[i].ip))) continue;
        known.address.type = 0;
        known.time = known.id = 0;  // the oldest are used for others first
    }
}

// And after it has made one, for which it does not clear the last id.
void remember_asker(const engine::netadr& from, const std::uint8_t* ip) {
    for (int i = 0; i < most_logins; ++i) {
        auto& known = login_at(i);
        if (known.connected || !is_same(known.address, from)) continue;
        if (askers[i].challenge != known.challenge) known.id = 0;
        askers[i].challenge = known.challenge;
        std::copy(ip, ip + 4, askers[i].ip);
        return;
    }
}

// The engine asks again about everyone after a change of map. False if this is nobody who is on.
bool find_real_ip(const engine::netadr& from, std::uint8_t* ip) {
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* const c = engine::client(i);
        unsigned part[4];
        if (engine::field<int>(c, engine::cl::state) < engine::cs_connected || !is_same(engine::chan(c).remote, from) || std::sscanf(real_address[i], "%u.%u.%u.%u:", &part[0], &part[1], &part[2], &part[3]) != 4) continue;
        std::copy(part, part + 4, ip);
        return true;
    }
    return false;
}

}  // namespace
