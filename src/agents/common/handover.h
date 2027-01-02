// Taking players over from another server, and handing them on.
#pragma once
#include "copied.h"
#include "proxy_link.h"

namespace {

constexpr std::int32_t flag_emulated = 1;  // by the test tools

struct blob {
    std::uint32_t magic, size;
    std::int32_t flags;
    char real_address[24];
    engine::carried player;
};

// ---- players still on their previous server's map ----
//
// The engine spots a client on an old map by the top half of a one-byte map id, which two
// servers can easily share. For an imported player the agent decides instead, by the whole id.
//
// Two servers often have the very same one, as each counts its maps from the start. Then the map state goes out together
// with a command, and nothing else does until that is confirmed, or the client would get the command without the map. A
// client that goes on talking and does not confirm it has lost it. One that says nothing is loading, and hears from us
// again after a while, as some give up on a server that is silent for 10 seconds.
//
// A server may also start its next game while someone is on their way in, perhaps with half of
// the last one sent. A client that gets a map it was not told to expect goes silent for good, so
// what is left of the old one is dropped, and the new one waits until the proxy has announced it.
struct arrival { bool pending; int gamestate_reliable, imported_at, last_packet, waits_since, old_id, new_id; bool unannounced; std::uint32_t restarted_at; bool rescued; std::uint32_t sent_at, heard_at; bool held; };
arrival arrivals[64];

constexpr std::uint32_t lost_after_ms = 1500, silent_for_ms = 5000;
bool (*has_same_map)(std::uint8_t* c);  // for a game that can tell in another way. Then nothing is held back

// Keeps the server from sending anything after the map state, and lets it again.
void hold(int slot) { engine::field<int>(engine::client(slot), engine::cl::next_snapshot_time) = engine::time() + 1000; arrivals[slot].held = true; }
void let_through(int slot) {
    if (arrivals[slot].held) engine::field<int>(engine::client(slot), engine::cl::next_snapshot_time) = engine::time();
    arrivals[slot].held = false;
}

void keep_holding(int slot) {
    auto& a = arrivals[slot];
    if (!a.pending || !a.held) return;
    if (engine::chan(engine::client(slot)).unsent_fragments) { a.sent_at = milliseconds(); return; }  // the rest of it has to go out
    const std::uint32_t now = milliseconds();
    if (std::min(now - a.sent_at, now - a.heard_at) > silent_for_ms) let_through(slot);
    else hold(slot);
}

// Whatever a server had not confirmed when it died, the client sends again to the next one: what was typed last, and may
// be what it died of. The first message of someone rescued has all of it, and nothing in there reaches the game. What
// they type on the way in is lost with it.
int repeating = -1;  // whose message is being read
bool is_repeated(int slot) { return slot == repeating; }

// The proxy may have given up on an import that ran late, leaving the player elsewhere.
// Or it has died, and the next one will want to finish the move.
// Long, because a client says nothing at all while it loads a map: 7 seconds in Black Ops II on a good computer.
constexpr int arrival_grace_ms = 45000;
// For someone who was there, and has said nothing since. The games wait for minutes, and may forget them when the next one begins.
constexpr int loading_grace_ms = 120000;

bool never_showed_up(int slot) {
    return arrivals[slot].pending &&
           engine::field<int>(engine::client(slot), engine::cl::last_packet_time) == arrivals[slot].imported_at;
}

// The engine keeps a slot for a few seconds after someone leaves, to tell them why. Nobody is
// listening once they have moved on, and with four slots a few seconds matter.
bool moved_on[64];

void (*on_let_go)(int slot, bool arrived);
void (*watch_rejoins)();  // in every frame, in games that have it

void let_go(std::uint8_t* c) {
    if (on_let_go) on_let_go(engine::slot_of(c), !arrivals[engine::slot_of(c)].pending);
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

// The round of a zombies game, from 1. 0 where there are none.
int (*round_now)() = [] { return 0; };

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
    let_through(slot);
    a.sent_at = 0;
    a.gamestate_reliable = 0;
    a.unannounced = true;
    a.restarted_at = milliseconds();
    tell_proxy("proxy.level", connection_id(c), level());
}

// Whether someone says they have a command that there cannot be. Then they have all, as far as we are concerned. Both numbers start at 0
// and only go up. A player who arrives can be somewhat ahead of what is known of them, see below.
bool confirmed_nonsense(std::uint8_t* c) {
    constexpr std::int64_t most_ahead = 1 << 16;
    auto& confirmed = engine::field<int>(c, engine::cl::reliable_acknowledge);
    const std::int64_t said = engine::field<int>(c, engine::cl::reliable_sequence);
    if (confirmed >= 0 && confirmed - said <= most_ahead) return false;
    confirmed = static_cast<int>(said);
    return true;
}

// The same for everybody. This has to come after what players sent, and before the game looks for what they still lack.
void correct_confirmed() {
    using namespace engine;
    if (!running()) return;
    for (int i = 0; i < max_clients(); ++i) if (field<int>(client(i), cl::state) != cs_free) confirmed_nonsense(client(i));
}

void on_client_message(void* message, std::uint8_t* c) {
    using namespace engine;
    repeating = -1;  // here, as the game can jump out of a message
    if (confirmed_nonsense(c)) return;  // no game of ours sends that, so what else it says does not matter
    const auto slot = static_cast<std::size_t>(slot_of(c));
    if (slot >= std::size(arrivals) || !arrivals[slot].pending) return execute_client_message(message, c);

    watch_arrival(static_cast<int>(slot));
    auto& a = arrivals[slot];
    if (a.unannounced && milliseconds() - a.restarted_at < announce_within_ms) return;
    a.unannounced = false;
    a.heard_at = milliseconds();
    // The copy of someone being rescued can be from before their last map. Whatever they name before they were sent a map
    // here is not from here.
    if (field<int>(c, cl::gamestate_message) == -1 && field<int>(c, cl::server_id) == server_id()) a.old_id = server_id();
    const bool same_id = a.old_id == server_id();
    const bool has_map_state = same_id ? a.sent_at && (has_same_map ? has_same_map(c) : field<int>(c, cl::reliable_acknowledge) >= a.gamestate_reliable) : field<int>(c, cl::server_id) == server_id();
    if (field<int>(c, cl::state) == cs_loading && has_map_state) {
        a.pending = false;
        let_through(static_cast<int>(slot));
        if (a.rescued) repeating = static_cast<int>(slot);
        execute_client_message(message, c);
        repeating = -1;
        return;
    }
    // Nothing in the message matters until then. It is not even readable for a rescued
    // player, whose last server took the text it is scrambled with down with it.
    const bool lost = same_id && !has_same_map && a.sent_at && !chan(c).unsent_fragments && milliseconds() - a.sent_at > lost_after_ms;
    if (!lost && field<int>(c, cl::message_acknowledge) <= field<int>(c, cl::gamestate_message)) return;
    if (same_id && !a.sent_at && !has_same_map) {
        // Someone who was loading when their server died has confirmed more than the proxy knows of. What confirms our map has
        // to come after all of it.
        auto& said = field<int>(c, cl::reliable_sequence);
        if (const int ahead = field<int>(c, cl::reliable_acknowledge) - said; ahead > 0 && ahead < 10000) said += ahead;
        print(c, "");
    }
    send_map_state(c);
    if (!same_id || field<int>(c, cl::state) != cs_loading) return;
    if (!a.sent_at) a.gamestate_reliable = field<int>(c, cl::reliable_sequence);
    a.sent_at = milliseconds();
    if (has_same_map) return;
    a.held = true;
    if (!chan(c).unsent_fragments) hold(static_cast<int>(slot));
}

// The copies that were last sent, by slot. The proxy fetches one of everyone every few seconds, and little of it changes.
struct sent_copy { std::uint64_t number = 0; std::vector<std::uint8_t> bytes; };
sent_copy sent_copies[64];

// The answer is a Copy: only what has changed, if the proxy has the last one.
reply copy_client(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return no_such_client();
    if (engine::field<int>(c, engine::cl::state) != engine::cs_active) return fail("client is still loading", cause::still_loading);
    if (const char* why = not_now(c)) return fail(why);

    static std::vector<std::uint8_t> bytes;
    bytes.assign(sizeof(blob), 0);
    auto& b = *reinterpret_cast<blob*>(bytes.data());
    b.magic = engine::carried_magic;
    b.size = sizeof(blob);
    b.flags = synthetic[engine::slot_of(c)] ? flag_emulated : 0;
    std::memcpy(b.real_address, real_address[engine::slot_of(c)], sizeof b.real_address);
    engine::save(c, b.player);
    // A message still going out in pieces counts as lost, like any other packet can be. Waiting
    // for it is no use: some games only finish it once the client has confirmed every piece, and
    // the proxy is holding the client's packets.
    if (engine::chan(c).unsent_fragments) ++b.player.outgoing_sequence;

    static std::uint64_t count;
    auto& last = sent_copies[engine::slot_of(c)];
    wire::writer w;
    w.number(1, ++count);
    if (r.base && r.base == last.number && last.bytes.size() == bytes.size()) {
        constexpr std::size_t apart = 8;  // another change costs about that much
        for (std::size_t at = 0; at < bytes.size();) {
            if (at + apart <= bytes.size() && !std::memcmp(&bytes[at], &last.bytes[at], apart)) { at += apart; continue; }
            if (bytes[at] == last.bytes[at]) { ++at; continue; }
            std::size_t end = at + 1;  // after the last byte that differs
            for (std::size_t i = end; i < bytes.size() && i < end + apart; ++i) if (bytes[i] != last.bytes[i]) end = i + 1;
            wire::writer change;
            change.number(1, at).text(2, {reinterpret_cast<const char*>(&bytes[at]), end - at});
            w.message(3, change.out);
            at = end;
        }
    }
    else w.text(2, {reinterpret_cast<const char*>(bytes.data()), bytes.size()});
    last.number = count;
    last.bytes.swap(bytes);
    return {true, "", {w.out.begin(), w.out.end()}};
}

// The engine then sees a client on an old map and sends it the current one.
reply import_client(const request& r) {
    if (r.payload.size() != sizeof(blob)) return fail("wrong payload size");
    static std::vector<std::uint64_t> copy(sizeof(blob) / sizeof(std::uint64_t) + 1);
    std::memcpy(copy.data(), r.payload.data(), sizeof(blob));
    auto& b = *reinterpret_cast<blob*>(copy.data());
    if (b.magic != engine::carried_magic || b.size != sizeof(blob)) return fail("wrong payload version");
    if (const char* const wrong = wrong_with(b.player)) return fail(wrong);
    const auto is_somebody_else = [&r](const std::string& id) { return !r.who.empty() && !id.empty() && !std::equal(id.begin(), id.end(), r.who.begin(), r.who.end(), [](char x, char y) { return std::tolower(static_cast<unsigned char>(x)) == std::tolower(static_cast<unsigned char>(y)); }); };
    constexpr char somebody_else[] = "the copy is of somebody else";
    if (is_somebody_else(engine::player_id(b.player))) return fail(somebody_else);
    std::string progress = r.arg;
    if (const char* const wrong = wrong_with_progress(progress, b.player)) return fail(wrong);
    if (r.client && *r.client != engine::connection_id(b.player)) return fail("the copy is of another connection");
    b.real_address[sizeof b.real_address - 1] = 0;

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
    if (slot < 0) return fail("server is full", cause::server_full);

    for (const auto forget : on_vacant) forget(slot);
    if (const char* refusal = engine::restore(slot, b.player, progress.c_str())) return fail(std::string("refused by game: ") + refusal);

    using namespace engine;
    auto* c = client(slot);
    const int restored_reliable = field<int>(c, cl::reliable_sequence);
    for (const auto offset : {cl::last_packet_time, cl::last_connect_time, cl::next_snapshot_time}) field<int>(c, offset) = time();
    field<int>(c, cl::gamestate_message) = -1;
    field<int>(c, cl::state) = cs_connected;
    userinfo_changed(c);
    // The game may have it from another place of the copy.
    if (is_somebody_else(engine::player_id(c))) {
        drop_client(c, "EXE_DISCONNECTED");
        moved_on[slot] = true;
        return fail(somebody_else);
    }
    // A text that both sides have: messages are scrambled with the last one, and what a server said just before it died is
    // not in the copy of someone being rescued.
    if (field<int>(c, cl::reliable_sequence) == restored_reliable) print(c, "");
    moved_on[slot] = false;
    arrivals[slot] = {true, 0, time(), time(), time(), b.player.server_id, server_id(), false, 0, r.arg != "-", 0, 0, false};
    synthetic[slot] = b.flags & flag_emulated;
    confirmed[slot] = r.is_certain ? account_of(engine::player_id(c)) : 0;
    std::memcpy(real_address[slot], b.real_address, sizeof b.real_address);
    real_address[slot][sizeof b.real_address - 1] = 0;

    return {true, level(), {}};
}

reply release_client(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return no_such_client();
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

void (*on_announced)(std::uint8_t* c);

// The proxy has told them to expect the map that started while they were on their way in.
reply announced(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c) return no_such_client();
    if (on_announced) on_announced(c);
    arrivals[engine::slot_of(c)].unannounced = false;
    return {true, "", {}};
}

void drop_no_shows() {
    using namespace engine;
    for (int i = 0; i < max_clients(); ++i) {
        auto& a = arrivals[i];
        auto* const c = client(i);
        if (!a.pending || field<int>(c, cl::state) < cs_connected) continue;
        if (const int packet = field<int>(c, cl::last_packet_time); packet != a.last_packet) { a.last_packet = packet; a.waits_since = time(); }
        // The game's clock, as it stands still while a map loads. In some games it starts over with the next one.
        a.waits_since = std::min(a.waits_since, time());
        if (time() - a.waits_since > (never_showed_up(i) ? arrival_grace_ms : loading_grace_ms)) let_go(c);
    }
}

bool offer_handover() {
    requests["copy"] = copy_client;
    requests["import"] = import_client;
    requests["release"] = release_client;
    requests["arrival"] = about_arrival;
    requests["announced"] = announced;
    on_vacant.push_back([](int slot) {
        arrivals[slot] = {}; synthetic[slot] = false; real_address[slot][0] = 0; sent_copies[slot] = {};
        if (engine::field<int>(engine::client(slot), engine::cl::state) == engine::cs_free) moved_on[slot] = false;
    });
    return engine::hook_messages(on_client_message);
}

}  // namespace
