// What both Black Ops II games share, which is everything but the addresses: they are two builds
// of one engine. engine.h of each defines those in engine::where, and includes this. See
// common/engine-interface.md for what the shared code expects.
//
// Nearly T5's, with other numbers. Differences: addresses are 20 bytes, settings are only read
// through functions, and there is code to take over players of another host, which restore follows.
//
// Part of the game (.conceal) is protected by its makers. Nothing in there is used or read.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "../common/settings.h"
#include "chat_hook.h"
#include "command_ring.h"
#include "log_hook.h"
#include "patch.h"
#include "plutonium.h"

namespace engine {

constexpr auto game = pluto::game::t6;

// 2 is someone coming back into their old slot.
enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 3, cs_loading = 4, cs_active = 5 };

constexpr std::uint32_t client_size = 0x4E180;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x18;
constexpr std::uint32_t userinfo = 0x730;  // start of the block that moves with the player
constexpr std::uint32_t command_text = 0xB30, commands = 0x4B34;  // commands: pointer into the text, time, type
constexpr std::uint32_t reliable_sequence = 0x5134, reliable_acknowledge = 0x5138, reliable_sent = 0x513C, message_acknowledge = 0x5140, gamestate_message = 0x5144;
constexpr std::uint32_t entity = 0x558C;  // end of that block
constexpr std::uint32_t name = 0x5590, clan = 0x55B0, commands_from = 0x55D8;  // the last: when, by this server's clock, they may type again
constexpr std::uint32_t local_login = 0x55E0, last_packet_time = 0x55E4, last_connect_time = 0x55E8, next_snapshot_time = 0x55EC, last_snapshot = 0x55F0;
constexpr std::uint32_t ping = 0x2F9F8, unsent_buffer = 0x2FA80, fragment_buffer = 0x3FA80;
constexpr std::uint32_t guid = 0x55C0;  // the lower half of the account's id. The engine's own guid, at 0x40280, stays 0
constexpr std::uint32_t script_id = 0x40284, is_bot = 0x4028C, server_id = 0x40290;
constexpr std::uint32_t stats = 0x40298;  // with which parts have arrived, then the player's identity
constexpr std::uint32_t told_until = 0x4E044, waiting = 0x4E078, waiting_end = 0x4E114;  // in there
constexpr std::uint32_t voice_flag = 0x4E120;
}  // namespace cl

struct netadr { std::uint8_t ip[4]; std::uint16_t port; std::uint8_t pad[2]; std::int32_t type, local, handle; };  // type 4 is a real address

// Whether it is from inside the server: a bot (type 0) or its own player (2). What comes over the network never has these.
inline bool is_inside(const netadr& a) { return a.type == 0 || a.type == 2; }
static_assert(sizeof(netadr) == 20);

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
    std::int32_t unsent_fragments, unknown, unsent_start, unsent_length;
    std::uint8_t* unsent_buffer;
    std::int32_t unsent_buffer_size;
};
static_assert(sizeof(netchan) == 0x50);

struct dvar;

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }
template <typename R, typename... A> R call(std::uint32_t address, A... arguments) { return reinterpret_cast<R(__cdecl*)(A...)>(address)(arguments...); }

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(where::clients) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(where::game_clients) + n * 0x57F8; }
inline int score(int n) { return field<std::int32_t>(game_client(n), 0x55C8); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x5410) == 3; }

// Someone who came through a login. Not bots, nor a "democlient", which only shows by having no address.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c) && chan(c).remote.type == 4; }
inline std::string player_id(std::uint8_t* c) { return std::to_string(field<int>(c, cl::guid)); }


inline int argc() { return at<std::int32_t>(where::command_argc + at<std::int32_t>(where::command_nesting) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(where::command_argv + at<std::int32_t>(where::command_nesting) * 4)[n] : ""; }
inline int dvar_integer(std::uint32_t pointer) { return call<int>(where::dvar_integer, at<dvar*>(pointer)); }
inline bool dvar_enabled(std::uint32_t pointer) { return at<dvar*>(pointer) && call<bool>(where::dvar_enabled, at<dvar*>(pointer)); }
inline const char* dvar_text(const char* name) {
    auto* d = call<dvar*>(where::dvar_find, name);
    has_setting = d;
    const char* text = d ? call<const char*>(where::dvar_text, d) : nullptr;
    return text ? text : "";
}

// Script function arguments and results, for the server's scripts. A missing or unsuitable argument
// ends the calling script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(where::script_string, 0, n);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(where::script_add_string, 0, text); }
inline void script_return(int value) { call<void>(where::script_add_integer, 0, value); }

inline int max_clients() { return dvar_integer(where::slots); }
inline bool running() { return at<std::uint8_t*>(where::clients) && dvar_enabled(where::is_running); }
inline std::int32_t& time() { return at<std::int32_t>(where::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(where::server_id); }
inline int maps_played() { return server_id() >> 4; }
inline const char* map_name() { return dvar_text("mapname"); }
inline const char* gametype() { return dvar_text("g_gametype"); }

// Client, reason, whether to tell them.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(where::drop, c, reason, 1); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(where::userinfo_changed, c); }
inline void send_map_state(std::uint8_t* c) { call<void>(where::map_state, c); }
// 1: may not be left out, as other commands are for someone who is still loading.
inline void print(std::uint8_t* c, const std::string& text) {
    const std::string prefix = text.empty() ? "O \"" : "+ \"\x15";  // a notice, which shows nothing if it is empty, or chat
    call<void>(where::send_command, c, 1, "%s", (prefix + text + "\"").c_str());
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
    return reinterpret_cast<connect_function>(connect_target ? connect_target : called_at(where::connect_call))(slot, script_id);
}
// Players also log in with \migrating\1, when a game goes on at another host. That takes over a slot and may ask nobody. No
// game does so with a server, so here it does nothing.
inline void __cdecl refuse_migration() {}
inline bool hook_login(connect_function hook) {
    for (const auto call : where::migration_calls) if (!redirect_call(call, where::migrate, reinterpret_cast<const void*>(&refuse_migration))) return false;
    connect_target = called_at(where::connect_call);
    return redirect_call(where::connect_call, connect_target, reinterpret_cast<const void*>(hook));
}
constexpr char login_id[] = "xuid";  // what a login calls the account
constexpr int login_base = 16;
constexpr std::uint32_t login_upper = 0;  // servers only use the lower half

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(where::text_new_map), "loadingnewmap\n%s\n%s") && !std::strcmp(reinterpret_cast<const char*>(where::text_qport), "error\nEXE_ERR_QPORT")
        && at<std::uint8_t>(where::connect_call) == 0xE8 && at<std::uint8_t>(where::execute_call) == 0xE8;
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x33433654;  // "T6C3"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t identity[cl::commands_from - cl::name];  // name, clan and account
    // Stats are asked for once, before the first map, so they come along.
    std::uint8_t stats[client_size - cl::stats];
};

using ring = command_ring<std::uint32_t>;

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) {
    std::int32_t id;
    std::memcpy(&id, p.identity + (cl::guid - cl::name), sizeof id);
    return std::to_string(id);
}

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = 0;  // of any length, see command_ring.h
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    p.connection[cl::command_text - 1 - cl::userinfo] = p.connection[cl::command_text + command_room - 1 - cl::userinfo] = 0;
    const auto next = *reinterpret_cast<const std::uint32_t*>(p.connection + (cl::command_text + command_room - cl::userinfo));  // where the next one goes
    const auto number = [&p](std::uint32_t at) { return *reinterpret_cast<const std::int32_t*>(p.connection + (at - cl::userinfo)); };
    if (next > command_room || !ring::are_places(p.connection + (cl::commands - cl::userinfo), number(cl::reliable_sequence), number(cl::reliable_acknowledge))) return "the copy's commands are wrong";
    p.identity[31] = p.identity[cl::clan + 7 - cl::name] = 0;
    // Up to where it has told them what has changed in their statistics. And what it was about to tell them, with how much there is.
    if (const auto told = *reinterpret_cast<const std::int32_t*>(p.stats + (cl::told_until - cl::stats)); told < 0 || told > 8 * static_cast<std::int32_t>(cl::told_until - cl::stats)) return "the copy's statistics are wrong";
    std::memset(p.stats + (cl::waiting - cl::stats), 0, cl::waiting_end - cl::waiting);
    if (p.remote.type != 4 || !is_qport(p.qport)) return "the copy's address is wrong";
    return nullptr;
}

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.dropped = n.dropped;
    p.qport = n.qport;
    p.server_id = field<int>(c, cl::server_id);
    p.remote = n.remote;
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    ring::to_places(p.connection + (cl::commands - cl::userinfo), c + cl::command_text);
    std::memcpy(p.identity, c + cl::name, sizeof p.identity);
    std::memcpy(p.stats, c + cl::stats, sizeof p.stats);
}

// Mirrors the engine's connect path from the point where the login has been accepted, and what
// it does for players of another host. Returns why the game refused, or null. For a rescue,
// progress is "<next message number>,<last command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    field<std::int8_t>(c, cl::local_login) = -1;  // none
    call<void>(where::fresh_slot, slot);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::name, p.identity, sizeof p.identity);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    ring::to_pointers(c + cl::commands, c + cl::command_text);
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(where::entities) + slot * at<std::uint32_t>(where::entity_size);

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = call<int>(where::new_script_id, 0);
    field<int>(c, cl::script_id) = script_id;

    call<void>(where::netchan_setup, 4, &chan(c), p.remote, p.qport, c + cl::unsent_buffer, 0x10000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::voice_flag) = 1;
    field<int>(c, cl::server_id) = p.server_id;
    field<int>(c, cl::last_snapshot) = -1;
    at<std::uint64_t>(where::expected + slot * 8) = 0;  // nobody is expected in this slot

    const char* refusal = connect(slot, static_cast<int>(script_id));
    if (refusal) std::memset(c, 0, client_size);
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline void __cdecl message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    execute_message = called_at(where::execute_call);
    return redirect_call(where::execute_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

// NET_AdrToString. Plutonium has its own status command, which calls it through a pointer.
inline const char* address_text(netadr a) { return call<const char*>(where::address_text, a); }
inline const char*(__cdecl* status_target)(netadr);
inline bool hook_status_addresses(const char*(__cdecl* target)(netadr)) {
    constexpr std::uint32_t load = 0x12B76204;  // mov edx, [pointer]
    if (!is_there(reinterpret_cast<const void*>(load), 6) || at<std::uint16_t>(load) != 0x158B || at<std::uint32_t>(load + 2) != 0x1261D380) return false;
    status_target = target;
    const auto pointer = reinterpret_cast<std::uint32_t>(&status_target);
    return write_code(load + 2, &pointer, sizeof pointer);
}

// G_Say(entity, target, 0 all or 1 team, text), at both places the say commands call it.
inline void(__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void __cdecl say_hook(const std::int32_t* entity, void* target, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    call<void>(where::say, entity, target, mode, text);
}
inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    hook_giving_chat(where::give_chat, where::give_chat_start);
    bool all = true;
    for (const auto address : {where::say_call, where::say_team_call}) all &= redirect_call(address, where::say, reinterpret_cast<const void*>(&say_hook));
    return all;
}

// ClientCommand, which gets whatever someone types, at the only place it is called from.
inline bool(__cdecl* typed_listener)(int slot);
inline std::uint32_t act_on_typed;
inline void __cdecl typed_hook(int slot) { if (!typed_listener(slot)) call<void>(act_on_typed, slot); }
inline bool hook_typed(bool(__cdecl* listener)(int)) {
    typed_listener = listener;
    act_on_typed = where::typed_call + 5 + at<std::int32_t>(where::typed_call + 1);
    return at<std::uint8_t>(where::typed_call) == 0xE8 && redirect_call(where::typed_call, act_on_typed, reinterpret_cast<const void*>(&typed_hook));
}

inline bool hook_log(void (*listener)(const char*)) { return hook_log_function(where::log_print, where::log_print_start, listener); }
inline int log_time() { return at<std::int32_t>(where::level_time); }
inline bool log_has_real_time() { return dvar_enabled(where::log_in_seconds); }  // g_logTimeStampInSeconds

}  // namespace engine
