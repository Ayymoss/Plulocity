// What Black Ops multiplayer and zombies share. They are separate programs built from one
// engine: the same functions and layouts at other addresses. Each has an engine.h that
// defines the addresses and offsets, then includes this.
//
// Servers run with -lan. Otherwise T5 receives through DemonWare's socket router, which only takes
// packets from clients that have greeted that one server: for that one see t5mp/side_door.h.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "../common/chat_hook.h"
#include "../common/command_ring.h"
#include "../common/log_hook.h"
#include "../common/patch.h"
#include "../common/plutonium.h"
#include "../common/settings.h"

namespace engine {

constexpr auto game = pluto::game::t5;

struct netadr { std::uint8_t bytes[16]; };

// Whether it is from inside the server: a bot (type 0) or its own player (2). What comes over the network never has these.
inline bool is_inside(const netadr& a) { std::int32_t type; std::memcpy(&type, a.bytes, sizeof type); return type == 0 || type == 2; }

// What a player's address has at the end on this server: see t5mp/side_door.h. They all come from the proxy.
inline std::uint32_t address_mark;

struct netchan {
    std::int32_t outgoing_sequence;
    std::int32_t socket;
    std::int32_t dropped;
    std::int32_t incoming_sequence;
    netadr remote;
    std::int32_t qport;
    std::int32_t fragment_sequence, fragment_length;
    std::uint8_t* fragment_buffer;
    std::int32_t fragment_buffer_size;
    std::int32_t unsent_fragments, unsent_start, unsent_length;
    std::uint8_t* unsent_buffer;
    std::int32_t unsent_buffer_size;
};
static_assert(sizeof(netchan) == 0x48);

struct dvar {
    std::uint8_t header[0x18];
    union { std::int32_t integer; const char* string; bool enabled; } current;
};

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }
template <typename R, typename... A> R call(std::uint32_t address, A... arguments) { return reinterpret_cast<R(__cdecl*)(A...)>(address)(arguments...); }

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(address::clients) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(address::game_clients) + n * gc::size; }
inline int score(int n) { return field<std::int32_t>(game_client(n), gc::score); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), gc::session_state) == 3; }

// Someone who came through a login. Not bots, nor the "democlient" that records matches,
// which only shows by having no address.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c) && chan(c).remote.bytes[0] != 0; }
inline std::string player_id(std::uint8_t* c) { return std::to_string(field<int>(c, cl::guid)); }


inline int argc() { return at<std::int32_t>(address::command_argc + at<std::int32_t>(address::command_nesting) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(address::command_argv + at<std::int32_t>(address::command_nesting) * 4)[n] : ""; }
inline const char* dvar_text(const char* name) {
    return setting_text<std::int32_t>(call<dvar*>(address::find_dvar, name), 0x10, 0, offsetof(dvar, current), 16);
}

// Script function arguments and results, for the server's scripts. A missing or unsuitable argument
// ends the calling script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(address::script_get_string, n, 0);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(address::script_add_string, text, 0); }
inline void script_return(int value) { call<void>(address::script_add_int, value, 0); }

inline int max_clients() { return at<dvar*>(address::com_maxclients)->current.integer; }
inline bool running() { return at<dvar*>(address::sv_running) && at<dvar*>(address::sv_running)->current.enabled && at<std::uint8_t*>(address::clients); }
inline std::int32_t& time() { return at<std::int32_t>(address::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(address::server_id); }
inline int maps_played() { return server_id() >> 4; }
inline const char* map_name() { return at<dvar*>(address::mapname)->current.string; }
inline const char* gametype() { return at<dvar*>(address::g_gametype)->current.string; }

// Client, reason, whether to tell them, whether to save their stats, which only multiplayer has.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(address::drop_client, c, reason, 1, 0); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(address::userinfo_changed, c); }
inline void send_map_state(std::uint8_t* c) { call<void>(address::send_map_state, c); }
// 1: may not be left out, as other commands are for someone who is still loading.
inline void print(std::uint8_t* c, const std::string& text) {
    const std::string prefix = text.empty() ? "e \"" : "h \"\x15";  // a notice, which shows nothing if it is empty, or chat
    call<void>(address::send_command, c, 1, "%s", (prefix + text + "\"").c_str());
}

// The only place SV_ExecuteClientMessage is called from. Plutonium has its own function
// called there, so whatever is found is what gets called.
inline std::uint32_t execute_message;
inline std::uint32_t called_at(std::uint32_t address) { return address + 5 + at<std::int32_t>(address + 1); }
inline void execute_client_message(void* message, std::uint8_t* c) { call<void>(execute_message, c, message); }

// Whatever the engine's own connect path calls, which Plutonium wraps. Not our own hook in front of it: see common/logins.h.
using connect_function = const char*(__cdecl*)(int slot, int script_id);
inline std::uint32_t connect_target;
inline const char* connect(int slot, int script_id) {
    return reinterpret_cast<connect_function>(connect_target ? connect_target : called_at(address::client_connect_call))(slot, script_id);
}
// Games do not go on at another host here, so there is nothing to do for that.
inline bool hook_login(connect_function hook) {
    connect_target = called_at(address::client_connect_call);
    return redirect_call(address::client_connect_call, connect_target, reinterpret_cast<const void*>(hook));
}
constexpr char login_id[] = "bdOnlineUserID";  // what a login calls the account. Servers know players by the lower half of it
constexpr std::uint32_t login_upper = 0;  // servers only use the lower half

inline bool is_supported() {
    return at<std::uint8_t>(address::client_connect_call) == 0xE8 && !std::strcmp(reinterpret_cast<const char*>(address::change_map_text), "loadingnewmap\n%s\n%s")
        && !std::strcmp(reinterpret_cast<const char*>(address::connected_text), "Going from CS_FREE to CS_CONNECTED for %s (num %i guid %i)\n");
}

// ---- moving a player ----
//
// The game's own: prepare_slot(slot) readies an emptied one. to_carry(connection, c) and arrived(c) are for what points
// into the player's structure, and are_commands_right(connection) checks that.
inline void prepare_slot(int slot);
inline void to_carry(std::uint8_t* connection, const std::uint8_t* c);
inline void arrived(std::uint8_t* c);
inline bool are_commands_right(std::uint8_t* connection);

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    // T5 asks for stats once, before the first map, so they come along.
    std::uint8_t stats[cl::stats_end - cl::stats];
};

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) { return std::to_string(p.guid); }

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = cl::command_bytes;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    if (!are_commands_right(p.connection)) return "the copy's commands are wrong";
    for (const auto at : cl::texts) p.stats[at + 32 - cl::stats] = 0;
    // Up to where it has told them what has changed in their statistics.
    if (const auto told = *reinterpret_cast<const std::int32_t*>(p.stats + (cl::told_until - cl::stats)); told < 0 || told > 8 * static_cast<std::int32_t>(cl::told_until - cl::stats)) return "the copy's statistics are wrong";
    if (std::int32_t type; std::memcpy(&type, p.remote.bytes, sizeof type), type != 4 || !is_qport(p.qport)) return "the copy's address is wrong";
    return nullptr;
}

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.dropped = n.dropped;
    p.qport = n.qport;
    p.server_id = field<int>(c, cl::server_id);
    p.guid = field<int>(c, cl::guid);
    p.remote = n.remote;
    if (address_mark) std::memset(p.remote.bytes + 12, 0, 4);
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    to_carry(p.connection, c);
    std::memcpy(p.stats, c + cl::stats, sizeof p.stats);
}

// Mirrors the engine's connect path from the point where the login has been accepted.
// Returns why the game refused, or null. For a rescue, progress is
// "<next message number>,<last command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    prepare_slot(slot);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    arrived(c);
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(address::entities) + slot * at<std::uint32_t>(address::entity_size);
    field<int>(c, cl::guid) = p.guid;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const auto script_id = call<cl::script_id_type>(address::alloc_script_id, 0);
    field<cl::script_id_type>(c, cl::script_id) = script_id;

    netadr remote = p.remote;
    if (address_mark) std::memcpy(remote.bytes + 12, &address_mark, 4);
    call<void>(address::netchan_setup, 1, &chan(c), remote, p.qport, c + cl::unsent_buffer, 0x10000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<std::uint8_t>(c, cl::voice_flag) = 1;
    field<int>(c, cl::server_id) = p.server_id;
    for (const auto offset : cl::none_yet) field<int>(c, offset) = -1;

    const char* refusal = connect(slot, static_cast<int>(script_id));
    if (refusal) std::memset(c, 0, client_size);
    else if (auto& id = field<int>(c, cl::logged_id); !id) id = p.guid;
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline void __cdecl message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    execute_message = called_at(address::execute_message_call);
    return redirect_call(address::execute_message_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

// NET_AdrToString, where the status command calls it for each player. There is another status
// command nearby, with teams, which is not the one admin tools use.
inline const char* address_text(netadr a) { return call<const char*>(address::address_text, a); }
inline bool hook_status_addresses(const char*(__cdecl* target)(netadr)) { return redirect_call(address::status_address_call, address::address_text, reinterpret_cast<const void*>(target)); }

// G_Say(entity, target, 0 all or 1 team, text), wherever the say commands call it.
inline void(__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void __cdecl say_hook(const std::int32_t* entity, void* target, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    call<void>(address::say, entity, target, mode, text);
}
inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    hook_giving_chat(address::give_chat, address::give_chat_start);
    bool all = true;
    for (const auto call_site : address::say_calls) all &= redirect_call(call_site, address::say, reinterpret_cast<const void*>(&say_hook));
    return all;
}

// ClientCommand, which gets whatever someone types, at the only place it is called from.
inline bool(__cdecl* typed_listener)(int slot);
inline std::uint32_t act_on_typed;
inline void __cdecl typed_hook(int slot) { if (!typed_listener(slot)) call<void>(act_on_typed, slot); }
inline bool hook_typed(bool(__cdecl* listener)(int)) {
    typed_listener = listener;
    act_on_typed = address::typed_call + 5 + at<std::int32_t>(address::typed_call + 1);
    return at<std::uint8_t>(address::typed_call) == 0xE8 && redirect_call(address::typed_call, act_on_typed, reinterpret_cast<const void*>(&typed_hook));
}

// ---- a server that is logged in to the online service ----

// What clients wrap their packets with, once this server has greeted them.
inline const std::uint8_t* session_id() { return &at<std::uint8_t>(address::session_id); }

inline bool hook_log(void (*listener)(const char*)) { return hook_log_function(address::log_print, address::log_print_start, listener); }
inline int log_time() { return at<std::int32_t>(address::level_time); }

}  // namespace engine
