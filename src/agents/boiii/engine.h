// Black Ops III's dedicated server with Ezz BOIII: where things are, and how to move a player.
// See common/engine-interface.md for what the shared code expects.
//
// Black Ops II's engine some years later, for 64 bits. Many names and addresses are in the source of
// BOIII (github.com/Ezz-lol/boiii-free), which also changes many of the functions used here. Those are
// looked up when it has, so that what it does still happens, after this.
//
// The makers of the game protect its code against changes, and BOIII turns that off. Nothing here does.
#pragma once
#include <ctime>
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "chat_hook.h"
#include "command_ring.h"
#include "log_hook.h"
#include "patch.h"
#include "plutonium.h"
#include "settings.h"

namespace engine {

constexpr const char* game_name = "Black Ops III (Ezz BOIII)";

// 2 is someone coming back into their old slot.
enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 3, cs_loading = 4, cs_active = 5 };

constexpr std::uint32_t client_size = 0xE5110;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x20;
constexpr std::uint32_t userinfo = 0;          // players do not send any
constexpr std::uint32_t command_text = 0x828;  // start of the block that moves with the player
constexpr std::uint32_t commands = 0x4830;     // of 16 bytes: pointer into the text, time, type
constexpr std::uint32_t reliable_sequence = 0x5030, reliable_acknowledge = 0x5034, reliable_sent = 0x5038, message_acknowledge = 0x503C, gamestate_message = 0x5040;
constexpr std::uint32_t entity = 0x5598;  // end of that block
constexpr std::uint32_t name = 0x55A0, xuid = 0x55D0, commands_from = 0x55E0;  // the last: when, by this server's clock, they may type again
constexpr std::uint32_t last_packet_time = 0x55E8, last_connect_time = 0x55EC, next_snapshot_time = 0x55F0, last_snapshot = 0x55F4;
constexpr std::uint32_t ping = 0xBB200, rate = 0xBB348, script_id = 0xBB358, is_bot = 0xBB360, server_id = 0xBB364;
constexpr std::uint32_t stats = 0xBB368, stats_end = 0xE0B7C;     // with which parts have arrived, and whether all have
constexpr std::uint32_t stats_view = 0xE0B80, more_stats_view = 0xE0BA8;  // for reading them
constexpr std::uint32_t history = 0x684, history_state = 0x704, history_none = 0x810;
}  // namespace cl

namespace where {
constexpr std::uintptr_t clients = 0x14A178E98, time = 0x14A178E84, server_id = 0x14A0BC544, is_running = 0x14948EE68, slots = 0x14948EE70;
constexpr std::uintptr_t entities = 0x14A0CFFF8, entity_size = 0x14A0D0000, players = 0x14A179660, message_events = 0x14A0BC620, game_clients = 0x1474F77B0, commands = 0x14944C740;
constexpr std::uintptr_t dvar_find = 0x140575540, dvar_integer = 0x140575C20, dvar_enabled = 0x140575740, dvar_mode = 0x1405002D0, dvar_in_mode = 0x140575D90;
constexpr std::uintptr_t drop = 0x14052F430, map_state = 0x140530330, send_command = 0x140537F10, score = 0x1402A77F0, fresh_history = 0x14052E360, statistics_kind = 0x1405002D0, open_stats = 0x14054B560, player_changed = 0x140279960;
constexpr std::uintptr_t new_script_id = 0x140165A50, free_script_id = 0x140537700, netchan_setup = 0x140519220;
constexpr std::uintptr_t connect_call = 0x14052F2B2, execute_call = 0x140537C4C, frame_call = 0x140537EC5, typed_call = 0x14052F81B;
constexpr std::uintptr_t migrate = 0x14052E1F0, migration_calls[] = {0x14052F02B};
constexpr std::uintptr_t find_sender = 0x1405373B0, stats_call = 0x14052D36D, loadout_call = 0x14052D0AE;
constexpr std::uintptr_t find_function = 0x1402E9850, find_method = 0x1402E99E0;  // BOIII starts these with a jump to its own
constexpr std::uintptr_t script_string = 0x140171490, script_add_string = 0x14016F320, script_add_integer = 0x14016F160;
constexpr std::uintptr_t rounds_played = 0x1475097BC;  // what setroundsplayed sets, which zombies calls at the start of each round
constexpr std::uintptr_t server_name = 0x14114D0E0, name_server = 0x14047F350;
constexpr std::uintptr_t incoming = 0x1498E1BE0, outgoing = 0x1498E1C70, message_lock = 0x14A638748, send_message = 0x140518990;
constexpr std::uintptr_t text_new_map = 0x140E86C18, text_qport = 0x140E86340;
// G_LogPrintf, where the client has a jump of its own, and what it reads the time from.
constexpr std::uintptr_t log_print = 0x1402A7BB0, level_time = 0x1474FDC94, log_in_seconds = 0x147102FA8;
}  // namespace where

struct netadr { std::uint8_t ip[4]; std::uint16_t port; std::uint8_t pad[2]; std::int32_t type, local; };  // type 3 is a real address
static_assert(sizeof(netadr) == 16);

struct netchan {
    std::int32_t outgoing_sequence;
    std::int32_t socket;
    std::int32_t incoming_sequence;
    netadr remote;
    std::int32_t qport;
    void* completed;
    std::int32_t status, timeout;
    std::int32_t unsent_fragments;  // whether the last map or other large message is still being confirmed
};
static_assert(offsetof(netchan, unsent_fragments) == 0x30);

struct typed_words { std::int32_t nesting, client[8], controller[8], shift[8], count[8]; const char** words[8]; };
struct dvar;

template <typename T> T& at(std::uintptr_t address) { return memory<T>(address); }
template <typename R, typename... A> R call(std::uintptr_t address, A... arguments) { return reinterpret_cast<R (*)(A...)>(address)(arguments...); }

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(where::clients) + n * static_cast<std::uintptr_t>(client_size); }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets: the account.
inline std::int64_t connection_id(std::uint8_t* c) { return field<std::int64_t>(c, cl::xuid); }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(where::game_clients) + n * 0x17200; }
inline int score(int n) { return call<int>(where::score, n); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x16AE0) == 3; }

// Someone who came through a login. Not bots.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c) && chan(c).remote.type == 3; }
inline std::string id_of(std::uint64_t account) {
    char text[24];
    std::snprintf(text, sizeof text, "%llx", static_cast<unsigned long long>(account));
    return text;
}
inline std::string player_id(std::uint8_t* c) { return id_of(field<std::uint64_t>(c, cl::xuid)); }


inline typed_words& typed_line() { return at<typed_words>(where::commands); }
inline int argc() { return typed_line().count[typed_line().nesting]; }
inline const char* argv(int n) { return n < argc() ? typed_line().words[typed_line().nesting][n] : ""; }
inline const char* dvar_text(const char* name) {
    constexpr std::uint32_t type = 0x1C;
    constexpr std::int32_t one_for_each_mode = 0xF;
    auto* d = call<dvar*>(where::dvar_find, name);
    if (d && memory<std::int32_t>(reinterpret_cast<std::uintptr_t>(d) + type) == one_for_each_mode) d = call<dvar*>(where::dvar_in_mode, d, call<int>(where::dvar_mode));
    return setting_text<std::int32_t>(d, type, 1, 0x28, 0x18);
}

// Script function arguments and results, for the server's scripts. A missing or unsuitable argument
// ends the calling script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(where::script_string, 0, n);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(where::script_add_string, 0, text); }
inline void script_return(int value) { call<void>(where::script_add_integer, 0, value); }

inline int max_clients() { return std::min(call<int>(where::dvar_integer, at<dvar*>(where::slots)), 64); }
inline bool running() { return at<std::uint8_t*>(where::clients) && at<dvar*>(where::is_running) && call<bool>(where::dvar_enabled, at<dvar*>(where::is_running)); }
inline std::int32_t& time() { return at<std::int32_t>(where::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(where::server_id); }
inline int maps_played() { return server_id() >> 4; }
// Packets name the server they are for, too, and are dropped by any other. So all of a network has one
// name. It is worked out from a text, which BOIII makes up when the server starts.
inline void share_name() {
    std::memset(reinterpret_cast<char*>(where::server_name), 0, 256);
    std::strcpy(reinterpret_cast<char*>(where::server_name), "Plulocity");
    call<void>(where::name_server, 0);
}
inline const char* map_name() { return dvar_text("mapname"); }
inline const char* gametype() { return dvar_text("g_gametype"); }

// Client, reason, whether to tell them, whether to take them off the lobby's list too.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(where::drop, c, reason, true, true); }
inline void send_map_state(std::uint8_t* c) { call<void>(where::map_state, c); }
// 1: may not be left out, as other commands are for someone who is still loading.
inline void print(std::uint8_t* c, const std::string& text) {
    // A notice, which shows nothing if it is empty, or chat: from no account, and to everyone rather than a team, as the client sends its own.
    const std::string command = text.empty() ? "; \"\"" : "v \"18446744073709551615 0 0 " + text + "\"";
    call<void>(where::send_command, c, 1, "%s", command.c_str());
}
// The engine works this out from what the login said, which it does not keep. What comes of it moves along instead.
inline void userinfo_changed(std::uint8_t* c) { call<void>(where::player_changed, slot_of(c)); }

inline std::uintptr_t execute_message;
inline std::uintptr_t called_at(std::uintptr_t address) { return address + 5 + at<std::int32_t>(address + 1); }
inline void execute_client_message(void* message, std::uint8_t* c) { call<void>(execute_message, c, message); }

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(where::text_new_map), "loadingnewmap\n%s\n%s") && !std::strcmp(reinterpret_cast<const char*>(where::text_qport), "error\nEXE_ERR_QPORT")
        && at<std::uint8_t>(where::connect_call) == 0xE8 && at<std::uint8_t>(where::execute_call) == 0xE8;
}

// ---- the layer that carries messages ----
//
// It numbers them itself, by account and channel. What a client sends may start with any number. What
// it is sent may not go back, except in a new session.

constexpr int to_client = 0, from_client = 1;

struct message {
    std::uint8_t pieces, complete, pad0[2];
    std::int32_t length;
    std::uint32_t sequence, pad1;
    std::int64_t account;
    std::uint8_t pad2[0xC];
    netadr remote;
    std::uint8_t pad4[0xC];
    message* next;
    std::uint8_t pad3[0x28];
    std::uint8_t forgotten, pad5;
    std::uint16_t session;
};
static_assert(offsetof(message, remote) == 0x24 && offsetof(message, next) == 0x40 && offsetof(message, session) == 0x72);

// The engine sends and receives in another thread.
struct message_guard {
    message_guard() { EnterCriticalSection(reinterpret_cast<CRITICAL_SECTION*>(where::message_lock)); }
    ~message_guard() { LeaveCriticalSection(reinterpret_cast<CRITICAL_SECTION*>(where::message_lock)); }
};

inline message* find_message(std::uintptr_t direction, int channel, std::int64_t account) {
    auto* m = at<message*>(direction + channel * 8);
    while (m && m->account != account) m = m->next;
    return m;
}

// A client goes on knowing the last session of a server's name, which here is that of the whole network, and once
// it has left, takes only a later one. So they do not start at 1 for someone new, but by the clock: one every 15
// seconds, which is more than anyone moves. It starts over after 11 days. Then a game that was already
// running before has to be restarted, if they leave and come back.
inline std::uint16_t session_by_clock() { return static_cast<std::uint16_t>(std::time(nullptr) / 15 % 0xFFFF + 1); }

// For each frame. Raises the session of those who have just logged in, and again, for a while, if they stay silent.
// Someone who is back before the server has let go of them has the same slot and account, but another time of login.
inline void raise_sessions() {
    struct arrival { std::int64_t account; std::int32_t login, since; int tries; };
    static arrival known[64];
    for (int i = 0; i < max_clients(); ++i) {
        auto* c = client(i);
        auto& a = known[i];
        if (field<int>(c, cl::state) < cs_connected || !connection_id(c)) { a = {}; continue; }
        const bool known_login = a.account == connection_id(c) && a.login == field<int>(c, cl::last_connect_time);
        if (known_login && (a.tries > 10 || time() - a.since < 3000)) continue;
        message_guard guard;
        auto* to = find_message(where::outgoing, to_client, connection_id(c));
        if (!to) continue;
        if (!known_login) {
            const bool is_back = a.account == connection_id(c);
            a = {connection_id(c), field<int>(c, cl::last_connect_time), time(), 0};
            to->session = std::max(static_cast<std::uint16_t>(is_back ? to->session + 1 : to->session), session_by_clock());
            continue;
        }
        const auto* from = find_message(where::incoming, from_client, a.account);
        if (from && !from->forgotten) { a.tries = 11; continue; }
        a.since = time();
        ++a.tries;
        if (to->session < 0xFFFF - 8) to->session += 8;
    }
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x33333754;  // "T733"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, qport, server_id, rate;
    std::uint16_t session, pad;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::command_text];
    std::uint8_t identity[cl::commands_from - cl::name];  // name, clan and account
    // Stats are asked for once, before the first map, so they come along.
    std::uint8_t stats[cl::stats_end - cl::stats];
};

inline std::int64_t connection_id(const carried& p) {
    std::int64_t account;
    std::memcpy(&account, p.identity + (cl::xuid - cl::name), sizeof account);
    return account;
}

inline std::string player_id(const carried& p) { return id_of(static_cast<std::uint64_t>(connection_id(p))); }

using ring = command_ring<std::uint64_t>;

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::command_text, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = 0;  // of any length, see command_ring.h
constexpr bool counts_their_messages = false;  // the layer below does, from any number
// The last session that they had.
template <typename F> bool goes_on_with_rest(const carried&, long long& session, long long&, F) { return session >= 0 && session <= 0xFFFF; }
inline const char* check_rest(carried& p) {
    p.connection[command_room - 1] = 0;
    const auto next = *reinterpret_cast<const std::uint32_t*>(p.connection + command_room);  // where the next one goes
    const auto number = [&p](std::uint32_t at) { return *reinterpret_cast<const std::int32_t*>(p.connection + (at - cl::command_text)); };
    if (next > command_room || !ring::are_places(p.connection + (cl::commands - cl::command_text), number(cl::reliable_sequence), number(cl::reliable_acknowledge))) return "the copy's commands are wrong";
    p.identity[31] = p.identity[39] = 0;  // name and clan
    if (!connection_id(p) || p.remote.type != 3) return "the copy's address is wrong";
    p.rate = std::max(p.rate, 1000);  // the least that the game takes
    return nullptr;
}

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.qport = n.qport;
    p.server_id = field<int>(c, cl::server_id);
    p.rate = field<int>(c, cl::rate);
    p.remote = n.remote;
    std::memcpy(p.connection, c + cl::command_text, sizeof p.connection);
    ring::to_places(p.connection + (cl::commands - cl::command_text), c + cl::command_text);
    std::memcpy(p.identity, c + cl::name, sizeof p.identity);
    std::memcpy(p.stats, c + cl::stats, sizeof p.stats);
    message_guard guard;
    const auto* m = find_message(where::outgoing, to_client, connection_id(c));
    p.session = m ? m->session : 0;
}

// Has the messages to a client start a session after the last server's, and takes theirs as they come.
inline void take_over_messages(std::uint8_t* c, std::uint16_t last_session) {
    const auto account = connection_id(c);
    auto remote = chan(c).remote;
    message_guard guard;
    if (auto* m = find_message(where::incoming, from_client, account)) { m->forgotten = 0; m->sequence = 0; m->session = 0; }
    // Only sending makes a place for them. This is in a session they have already left, so they ignore it.
    if (!find_message(where::outgoing, to_client, account)) {
        const std::uint8_t nothing = 0;
        call<void>(where::send_message, 0, to_client, 1, &nothing, std::size_t{1}, account, &remote, nullptr, "plulocity");
    }
    if (auto* m = find_message(where::outgoing, to_client, account)) { m->forgotten = 0; m->sequence = 1; m->session = std::max(static_cast<std::uint16_t>(last_session + 1), session_by_clock()); }
}

// The game has read a login, and checked whose key it is signed with, by the time it asks its scripts whether they want this player.
// Bots have addresses of another type. Whoever is handed over was let in at their last server, and goes around this.
inline std::uintptr_t connect_before;  // 0 until this is in place
inline const char* (*why_not)(const std::uint8_t* ip);
inline const char* connect_hook(int slot, int script_id) {
    const auto& from = chan(client(slot)).remote;
    if (from.type == 3) if (const char* const refusal = why_not(from.ip)) return refusal;
    return call<const char*>(connect_before, slot, script_id);
}
inline std::uintptr_t own_connect() { return connect_before ? connect_before : called_at(where::connect_call); }
// For a game that goes on at another host. None comes to a server behind the proxy.
inline void refuse_migration() {}
inline bool hook_logins(const char* (*why)(const std::uint8_t*)) {
    why_not = why;
    for (const auto call : where::migration_calls) if (!redirect_call(call, where::migrate, reinterpret_cast<const void*>(&refuse_migration))) return false;
    connect_before = called_at(where::connect_call);
    return redirect_call(where::connect_call, connect_before, reinterpret_cast<const void*>(&connect_hook));
}

// Mirrors the engine's connect path from the point where the login has been accepted. Returns why the
// game refused, or null. For a rescue, progress is "<next message number>,<last command received>,<session>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0, session = p.session;
    const bool rescue = std::sscanf(progress, "%d,%d,%d", &next_message, &last_command, &session) == 3;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    std::memcpy(c + cl::command_text, p.connection, sizeof p.connection);
    std::memcpy(c + cl::name, p.identity, sizeof p.identity);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    ring::to_pointers(c + cl::commands, c + cl::command_text);
    // As the engine does for a player it has saved.
    call<bool>(where::open_stats, call<int>(where::statistics_kind), c + cl::stats, -1, 0x25800, c + cl::stats_view, c + cl::more_stats_view);
    field<std::uint8_t*>(c, cl::entity) = at<std::uint8_t*>(where::entities) + slot * at<std::int32_t>(where::entity_size);

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = call<int>(where::new_script_id, 0);
    field<int>(c, cl::script_id) = script_id;
    field<int>(c, cl::rate) = p.rate;

    auto remote = p.remote;
    call<void>(where::netchan_setup, 4, &chan(c), &remote, p.qport);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.completed = at<void*>(where::message_events + slot * 8);
    call<void>(where::fresh_history, c);
    field<int>(c, cl::server_id) = p.server_id;
    field<int>(c, cl::last_snapshot) = -1;
    at<std::int64_t>(where::players + slot * 8) = connection_id(c);
    take_over_messages(c, static_cast<std::uint16_t>(session));

    // Whatever the engine's own connect path calls.
    const char* refusal = call<const char*>(own_connect(), slot, script_id);
    if (refusal) {
        call<void>(where::free_script_id, c);
        at<std::int64_t>(where::players + slot * 8) = 0;
        std::memset(c, 0, client_size);
    }
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline bool (*is_from_proxy)(const std::uint8_t* ip);
// The engine goes on sending to where the login came from. The next proxy sends from somewhere else.
inline void follow_address(std::uint8_t* c) {
    message_guard guard;
    if (const auto* m = find_message(where::incoming, from_client, connection_id(c)); m && m->remote.type == 3 && is_from_proxy(m->remote.ip)) {
        chan(c).remote = m->remote;
        chan(c).incoming_sequence = static_cast<std::int32_t>(m->sequence);  // the engine does not use it any more
    }
}
// Statistics and loadouts say whose they are by a number that anyone can send, from the right address.
// Behind the proxy everybody has that, so the port has to be right too.
inline std::uint8_t* sender_hook(const netadr* from, int qport) {
    for (int i = 0; i < max_clients(); ++i) {
        auto* c = client(i);
        const auto& n = chan(c);
        if (field<int>(c, cl::state) != cs_free && n.qport == qport && !std::memcmp(n.remote.ip, from->ip, 4) && n.remote.port == from->port) return c;
    }
    return nullptr;
}
inline void message_hook(std::uint8_t* c, void* message) {
    follow_address(c);
    message_target(message, c);
}
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    execute_message = called_at(where::execute_call);
    for (const auto address : {where::stats_call, where::loadout_call})
        if (!redirect_call(address, where::find_sender, reinterpret_cast<const void*>(&sender_hook))) return false;
    return redirect_call(where::execute_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

inline const char* address_text(const netadr& a) {
    static char text[24];
    std::snprintf(text, sizeof text, "%u.%u.%u.%u:%u", a.ip[0], a.ip[1], a.ip[2], a.ip[3], static_cast<unsigned>(a.port));
    return text;
}
// Where the status command writes an address.
inline const char* (*shown_address)(netadr);
inline std::uintptr_t address_before;
inline const char* status_address_hook(const netadr* a) {
    const char* text = shown_address(*a);
    return text ? text : call<const char*>(address_before, a);
}
inline bool hook_status_addresses(const char* (*shown)(netadr)) {
    constexpr std::uintptr_t status_call = 0x14052C633;
    shown_address = shown;
    address_before = called_at(status_call);
    return redirect_call(status_call, address_before, reinterpret_cast<const void*>(&status_address_hook));
}

// Chat, passed on by the hook for typed commands in agent.cpp, where BOIII takes it too.
inline void (*say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline bool hook_chat(void (*listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    return can_withhold_chat = true;
}

inline bool hook_log(void (*listener)(const char*)) { return hook_log_jump(where::log_print, listener); }
inline int log_time() { return memory<std::int32_t>(where::level_time); }
// g_logTimeStampInSeconds
inline bool log_has_real_time() { return memory<void*>(where::log_in_seconds) && call<bool>(where::dvar_enabled, memory<void*>(where::log_in_seconds)); }

}  // namespace engine
