// Taking players over from another server, and handing them on.
#pragma once
#include "common.h"

namespace {

struct blob {
    std::uint32_t magic, size;
    std::int32_t synthetic;  // an emulated player from the test tools
    char real_address[24];
    engine::carried player;
};

// ---- players still on their previous server's map ----
//
// The engine spots a client on an old map by the top half of a one-byte map id, which two
// servers can easily share. For an imported player the agent decides instead, by the whole
// byte: the bottom half is the server's own number, so ids from different servers differ.
//
// Should the ids match anyway (a map restart also counts in the bottom half), the fallback
// is that importing queues commands, which the client can only confirm once it has them.
// That can be wrong if the map state is lost and more commands follow it.
//
// A server may also start its next game while someone is on their way in, perhaps with half of
// the last one sent. A client that gets a map it was not told to expect goes silent for good, so
// what is left of the old one is dropped, and the new one waits until the proxy has announced it.
struct arrival { bool pending; int gamestate_reliable, imported_at, old_id, new_id; bool unannounced; std::uint32_t restarted_at; bool rescued; };
arrival arrivals[64];

// Whatever a server had not confirmed when it died, the client sends again to the next one: what was typed last, and may
// be what it died of. The first message of someone rescued has all of it, and nothing in there reaches the game. What
// they type on the way in is lost with it.
int repeating = -1;  // whose message is being read
bool is_repeated(int slot) { return slot == repeating; }

// The proxy may have given up on an import that ran late, leaving the player elsewhere.
// Or it has died, and the next one will want to finish the move.
// Long, because a client says nothing at all while it loads a map: 7 seconds in Black Ops II on a good computer.
constexpr int arrival_grace_ms = 45000;

bool never_showed_up(int slot) {
    return arrivals[slot].pending &&
           engine::field<int>(engine::client(slot), engine::cl::last_packet_time) == arrivals[slot].imported_at;
}

// The engine keeps a slot for a few seconds after someone leaves, to tell them why. Nobody is
// listening once they have moved on, and with four slots a few seconds matter.
bool moved_on[64];

void let_go(std::uint8_t* c) {
    engine::drop_client(c, "EXE_DISCONNECTED");
    moved_on[engine::slot_of(c)] = true;
}

bool is_open(int slot) {
    const int state = engine::field<int>(engine::client(slot), engine::cl::state);
    return state == engine::cs_free || (state == engine::cs_zombie && moved_on[slot]);
}

// Why someone cannot be handed on just now, in games that have more to it than whether they are playing.
const char* (*not_now)(std::uint8_t* c) = [](std::uint8_t*) -> const char* { return nullptr; };

// What a client has to be told to load this server's map, for the adapter's ChangeMap. A game that
// says more than the map and mode when it changes maps itself adds that here, each after a space.
std::string (*more_about_level)() = [] { return std::string(); };
std::string level() { return std::string(engine::map_name()) + " " + engine::gametype() + more_about_level(); }

// Without a proxy to announce it, sending the map anyway is the better bet.
constexpr std::uint32_t announce_within_ms = 1500;

void watch_arrival(int slot) {
    using namespace engine;
    auto& a = arrivals[slot];
    if (!a.pending || a.new_id == server_id()) return;
    auto* c = client(slot);
    if (chan(c).unsent_fragments) { chan(c).unsent_fragments = 0; ++chan(c).outgoing_sequence; }
    field<int>(c, cl::gamestate_message) = -1;
    a.new_id = server_id();
    a.unannounced = true;
    a.restarted_at = milliseconds();
    if (events.size() < max_events) events.push_back("> " + std::to_string(connection_id(c)) + " " + level());
}

void on_client_message(void* message, std::uint8_t* c) {
    using namespace engine;
    repeating = -1;  // here, as the game can jump out of a message
    const auto slot = static_cast<std::size_t>(slot_of(c));
    if (slot >= std::size(arrivals) || !arrivals[slot].pending) return execute_client_message(message, c);

    watch_arrival(static_cast<int>(slot));
    auto& a = arrivals[slot];
    if (a.unannounced && milliseconds() - a.restarted_at < announce_within_ms) return;
    a.unannounced = false;
    const bool has_map_state = a.old_id != server_id() ? field<int>(c, cl::server_id) == server_id()
                                                       : field<int>(c, cl::reliable_acknowledge) >= a.gamestate_reliable;
    if (field<int>(c, cl::state) == cs_loading && has_map_state) {
        a.pending = false;
        if (a.rescued) repeating = static_cast<int>(slot);
        execute_client_message(message, c);
        repeating = -1;
        return;
    }
    // Nothing in the message matters until then. It is not even readable for a rescued
    // player, whose last server took the text it is scrambled with down with it.
    if (field<int>(c, cl::message_acknowledge) <= field<int>(c, cl::gamestate_message)) return;
    send_map_state(c);
    if (field<int>(c, cl::state) == cs_loading) a.gamestate_reliable = field<int>(c, cl::reliable_sequence);
}

reply export_client(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return fail("no such client");
    if (engine::field<int>(c, engine::cl::state) != engine::cs_active) return fail("client is still loading");
    if (const char* why = not_now(c)) return fail(why);

    reply out{true, "", std::vector<std::uint8_t>(sizeof(blob))};
    auto& b = *reinterpret_cast<blob*>(out.payload.data());
    b.magic = engine::carried_magic;
    b.size = sizeof(blob);
    b.synthetic = synthetic[engine::slot_of(c)];
    std::memcpy(b.real_address, real_address[engine::slot_of(c)], sizeof b.real_address);
    engine::save(c, b.player);
    // A message still going out in pieces counts as lost, like any other packet can be. Waiting
    // for it is no use: some games only finish it once the client has confirmed every piece, and
    // the proxy is holding the client's packets.
    if (engine::chan(c).unsent_fragments) ++b.player.outgoing_sequence;
    return out;
}

// The engine then sees a client on an old map and sends it the current one.
reply import_client(const request& r) {
    if (r.payload.size() != sizeof(blob)) return fail("wrong payload size");
    const auto& b = *reinterpret_cast<const blob*>(r.payload.data());
    if (b.magic != engine::carried_magic || b.size != sizeof(blob)) return fail("wrong payload version");

    int slot = -1, vacated = -1;
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        const int state = engine::field<int>(c, engine::cl::state);
        if (state != engine::cs_free && engine::connection_id(c) == engine::connection_id(b.player)) {
            if (state >= engine::cs_connected) {
                if (!never_showed_up(i)) return fail("client is already here");
                let_go(c);
            }
            slot = i;  // Left moments ago. Must be reused: the engine would match packets to it first.
            break;
        }
        if (state == engine::cs_free && slot < 0) slot = i;
        if (is_open(i) && vacated < 0) vacated = i;
    }
    if (slot < 0) slot = vacated;
    if (slot < 0) return fail("server is full");

    for (const auto forget : on_vacant) forget(slot);
    if (const char* refusal = engine::restore(slot, b.player, r.arg.c_str())) return fail(std::string("refused by game: ") + refusal);

    using namespace engine;
    auto* c = client(slot);
    const int restored_reliable = field<int>(c, cl::reliable_sequence);
    for (const auto offset : {cl::last_packet_time, cl::last_connect_time, cl::next_snapshot_time}) field<int>(c, offset) = time();
    field<int>(c, cl::gamestate_message) = -1;
    field<int>(c, cl::state) = cs_connected;
    userinfo_changed(c);
    // Something to confirm, for when the map ids are the same. And a text that both sides have: messages are scrambled
    // with the last one, and what a server said just before it died is not in the copy of someone being rescued.
    if (field<int>(c, cl::reliable_sequence) == restored_reliable) print(c, "");
    moved_on[slot] = false;
    arrivals[slot] = {true, 0, time(), b.player.server_id, server_id(), false, 0, r.arg != "-"};
    synthetic[slot] = b.synthetic != 0;
    std::memcpy(real_address[slot], b.real_address, sizeof b.real_address);
    real_address[slot][sizeof b.real_address - 1] = 0;

    return {true, level(), {}};
}

reply release_client(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return fail("no such client");
    let_go(c);
    return {true, "", {}};
}

// For a proxy that finds someone on two servers, because the last one died in the middle of
// moving them: what import answered, if they are still on their way in here.
reply about_arrival(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c || !arrivals[engine::slot_of(c)].pending) return fail("not on their way in");
    return {true, level(), {}};
}

// The proxy has told them to expect the map that started while they were on their way in.
reply announced(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return fail("no such client");
    arrivals[engine::slot_of(c)].unannounced = false;
    return {true, "", {}};
}

void drop_no_shows() {
    for (int i = 0; i < engine::max_clients(); ++i)
        if (engine::field<int>(engine::client(i), engine::cl::state) >= engine::cs_connected && never_showed_up(i)
            && engine::time() - arrivals[i].imported_at > arrival_grace_ms) let_go(engine::client(i));
}

bool offer_handover() {
    requests["export"] = export_client;
    requests["import"] = import_client;
    requests["release"] = release_client;
    requests["arrival"] = about_arrival;
    requests["announced"] = announced;
    on_vacant.push_back([](int slot) {
        arrivals[slot] = {}; synthetic[slot] = false; real_address[slot][0] = 0;
        if (engine::field<int>(engine::client(slot), engine::cl::state) == engine::cs_free) moved_on[slot] = false;
    });
    return engine::hook_messages(on_client_message);
}

}  // namespace
