// Modern Warfare 3 multiplayer (iw5mp.exe, as shipped with Plutonium r5417): where things are, and
// how to move a player. See common/engine-interface.md for what the shared code expects.
//
// Another studio's engine than Treyarch's, but the parts used here are the same as in T6, down to
// taking over players of another host. Every argument is on the stack. Messages are scrambled with
// the client's challenge as well, so that has to come along: it is in the block of the connection.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "chat_hook.h"
#include "log_hook.h"
#include "patch.h"
#include "plutonium.h"
#include "settings.h"

namespace engine {

constexpr const char* game_name = "Modern Warfare 3";
constexpr auto game = pluto::game::iw5;

// 2 is someone coming back into their old slot.
enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 3, cs_loading = 4, cs_active = 5 };

constexpr std::uint32_t client_size = 0x78698;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x18;
constexpr std::uint32_t userinfo = 0x670;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x20E70, reliable_acknowledge = 0x20E74, reliable_sent = 0x20E78, message_acknowledge = 0x20E7C, gamestate_message = 0x20E84;
constexpr std::uint32_t entity = 0x21428;  // end of that block
constexpr std::uint32_t name = 0x2142C;  // then title, clan tag and rank
constexpr std::uint32_t commands_from = 0x21468;  // when, by this server's clock, they may type again
constexpr std::uint32_t last_packet_time = 0x2146C, last_connect_time = 0x21470, next_snapshot_time = 0x21474, ping = 0x21484;
constexpr std::uint32_t unsent_buffer = 0x214A0, fragment_buffer = 0x414A0;
constexpr std::uint32_t login = 0x41CA0;  // starts with the player's id, as 16 hexadecimal digits
constexpr std::uint32_t script_id = 0x41CB2, is_bot = 0x41CB4, server_id = 0x41CB8;
constexpr std::uint32_t stats = 0x41CBC;  // with which parts have arrived, then the account's id
constexpr std::uint32_t stats_end = 0x452D0;
}  // namespace cl

namespace where {
constexpr std::uint32_t clients = 0x4B5CF90, slots = 0x4B5CF8C, time = 0x4B5CF80, server_id = 0x20F9300, is_running = 0x1CEF588;
constexpr std::uint32_t game_clients = 0x1C6D4D8, entities = 0x2108208;
constexpr std::uint32_t command_nesting = 0x1CAA998, command_argc = 0x1CAA9DC, command_argv = 0x1CAA9FC;
constexpr std::uint32_t dvar_find = 0x5BDCC0;
constexpr std::uint32_t drop = 0x570980, userinfo_changed = 0x571410, map_state = 0x570FC0, send_command = 0x575DE0;
constexpr std::uint32_t new_script_id = 0x565550, netchan_setup = 0x55BEC0, connect_call = 0x573042, migrate = 0x572550, migration_calls[] = {0x572C5B}, execute_call = 0x57699A;
constexpr std::uint32_t sending_call = 0x5774B3, sending = 0x576F00;  // where the server's frame has everybody sent theirs
constexpr std::uint32_t team_view = 0x5707B0;  // who a player hears
constexpr std::uint32_t script_string = 0x56A3D0, script_add_string = 0x56AC00, script_add_integer = 0x56AA20;
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x502980;
constexpr std::uint8_t give_chat_start[] = {0x81, 0xEC, 0xC0, 0, 0, 0};
constexpr std::uint32_t say = 0x502B60, typed_call = 0x57192A;
constexpr std::uint32_t text_new_map = 0x80B94C, text_connected = 0x80AC50;
// The game has no G_LogPrintf of its own any more. Plutonium has one, which the game calls here.
constexpr std::uint32_t log_print_call = 0x50ACCE, level_time = 0x1C6D980;
constexpr std::uint8_t log_print_start[] = {0x55, 0x8B, 0xEC, 0x6A, 0xFF};
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x555724, goodbye_call = 0x574AE1;
}  // namespace where

struct netadr { std::int32_t type; std::uint8_t ip[4]; std::uint16_t port; std::uint8_t rest[14]; };  // type 4 is a real address

// Whether it is from inside the server: a bot (type 0) or its own player (2). What comes over the network never has these.
inline bool is_inside(const netadr& a) { return a.type == 0 || a.type == 2; }
static_assert(sizeof(netadr) == 24);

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
static_assert(sizeof(netchan) == 0x50);

struct dvar {
    std::uint8_t header[0xC];
    union { std::int32_t integer; const char* string; bool enabled; } current;
};

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }
template <typename R, typename... A> R call(std::uint32_t address, A... arguments) { return reinterpret_cast<R(__cdecl*)(A...)>(address)(arguments...); }

inline std::uint8_t* client(int n) { return reinterpret_cast<std::uint8_t*>(where::clients + n * client_size); }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uint32_t>(c) - where::clients) / client_size); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(where::game_clients) + n * 0x38EC; }
inline int score(int n) { return field<std::int32_t>(game_client(n), 0x3324); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x33D0) == 3; }

// Someone who came through a login. Not bots, nor whatever else has no address.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c) && chan(c).remote.type == 4; }
inline std::string id_from(const std::uint8_t* login) {
    const auto* text = reinterpret_cast<const char*>(login);
    std::string id(text, strnlen(text, 16));
    if (id.empty()) return "0";
    // Games may leave out zeros at the front. Everyone has to have one id, not two.
    if (is_hexadecimal(id) && id.find_first_not_of("0123456789abcdefABCDEF") == std::string::npos) id.insert(0, 16 - id.size(), '0');
    return id;
}
inline std::string player_id(std::uint8_t* c) { return id_from(c + cl::login); }


inline int argc() { return at<std::int32_t>(where::command_argc + at<std::int32_t>(where::command_nesting) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(where::command_argv + at<std::int32_t>(where::command_nesting) * 4)[n] : ""; }
inline const char* dvar_text(const char* name) {
    return setting_text<std::uint8_t>(call<const dvar*>(where::dvar_find, name), 8, 0, offsetof(dvar, current), 16);
}

// Script function arguments and results. A missing or unsuitable argument ends the calling
// script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(where::script_string, n);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(where::script_add_string, text); }
inline void script_return(int value) { call<void>(where::script_add_integer, value); }

inline int max_clients() { return at<std::int32_t>(where::slots); }
inline bool running() { return at<dvar*>(where::is_running) && at<dvar*>(where::is_running)->current.enabled; }
inline std::int32_t& time() { return at<std::int32_t>(where::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(where::server_id); }
inline int maps_played() { return server_id() >> 4; }
inline const char* map_name() { return dvar_text("mapname"); }
inline const char* gametype() { return dvar_text("g_gametype"); }

// Client, reason, whether to tell them.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(where::drop, c, reason, 1); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(where::userinfo_changed, c); }
// 1: may not be left out, as other commands are for someone who is still loading.
inline void print(std::uint8_t* c, const std::string& text) {
    const std::string prefix = text.empty() ? "e \"" : "T \"\x15";  // a notice, which shows nothing if it is empty, or chat
    call<void>(where::send_command, c, 1, "%s", (prefix + text + "\"").c_str());
}

// SV_SendClientGameState takes the client in esi.
inline void send_map_state(std::uint8_t* c) {
    std::uint32_t eax, ecx, edx = where::map_state;
    asm volatile("call *%%edx" : "=a"(eax), "=c"(ecx), "+d"(edx) : "S"(c) : "ebx", "edi", "memory", "cc", "xmm0", "xmm1", "xmm2", "xmm3", "xmm4", "xmm5", "xmm6", "xmm7");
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
// Players are known by all of their id here, and only the lower half is the account. This is the upper half of real ones.
constexpr std::uint32_t login_upper = 0x01000000;

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(where::text_new_map), "loadingnewmap\n%s\n%s") && !std::strcmp(reinterpret_cast<const char*>(where::text_connected), "connectResponse %i")
        && at<std::uint8_t>(where::connect_call) == 0xE8 && at<std::uint8_t>(where::execute_call) == 0xE8;
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x31355749;  // "IW51"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t identity[cl::commands_from - cl::name];
    std::uint8_t login[cl::script_id - cl::login];
    // Stats are asked for once, before the first map, so they come along.
    std::uint8_t stats[cl::stats_end - cl::stats];
};

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) { return id_from(p.login); }

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = 0x408;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    p.identity[15] = p.identity[41] = p.identity[55] = p.login[16] = 0;  // name, title, clan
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
    std::memcpy(p.identity, c + cl::name, sizeof p.identity);
    std::memcpy(p.login, c + cl::login, sizeof p.login);
    std::memcpy(p.stats, c + cl::stats, sizeof p.stats);
}

// Mirrors the engine's connect path from the point where the login has been accepted.
// Returns why the game refused, or null. For a rescue, progress is "<next message number>,<last
// command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::name, p.identity, sizeof p.identity);
    std::memcpy(c + cl::login, p.login, sizeof p.login);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(where::entities) + slot * 0x274;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const auto script_id = call<std::uint16_t>(where::new_script_id);
    field<std::uint16_t>(c, cl::script_id) = script_id;

    call<void>(where::netchan_setup, 4, &chan(c), p.remote, p.qport, c + cl::unsent_buffer, 0x20000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::server_id) = p.server_id;

    const char* refusal = connect(slot, static_cast<int>(script_id));
    if (refusal) std::memset(c, 0, client_size);
    else field<int>(game_client(slot), 0x3438) = call<int>(where::team_view, slot);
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

// What Plutonium has for frames comes after everybody was sent theirs. This is just before that, on the server's own thread.
inline void (*before_sending)();
inline void __cdecl sending_hook() { before_sending(); call<void>(where::sending); }
inline bool hook_sending(void (*target)()) { before_sending = target; return redirect_call(where::sending_call, where::sending, reinterpret_cast<const void*>(&sending_hook)); }

inline const char* address_text(const netadr& a) {
    static char text[24];
    std::snprintf(text, sizeof text, "%u.%u.%u.%u:%u", a.ip[0], a.ip[1], a.ip[2], a.ip[3], static_cast<unsigned>((a.port << 8 | a.port >> 8) & 0xFFFF));
    return text;
}
// Plutonium has its own status command, which calls its own function for this.
inline const char*(__cdecl* status_target)(netadr);
inline const char* __cdecl status_hook(const netadr* a) { return status_target(*a); }
inline bool hook_status_addresses(const char*(__cdecl* target)(netadr)) {
    status_target = target;
    constexpr std::uintptr_t call_at = 0x12AC2F5D;
    return is_there(reinterpret_cast<const void*>(call_at), 5) && redirect_call(call_at, 0x12A9F930, reinterpret_cast<const void*>(&status_hook));
}

// Where the server acts on what a player typed, chat included. True from the listener if that is done with.
inline bool(__cdecl* typed_listener)(int slot);
inline std::uint32_t act_on_typed;
inline void __cdecl typed_hook(int slot) { if (!typed_listener(slot)) call<void>(act_on_typed, slot); }
inline bool hook_typed(bool(__cdecl* listener)(int)) {
    typed_listener = listener;
    act_on_typed = called_at(where::typed_call);
    return redirect_call(where::typed_call, act_on_typed, reinterpret_cast<const void*>(&typed_hook));
}

// G_Say(entity, target, 0 all or 1 team, text). Plutonium calls it from its own say commands, so
// this takes the place of its first instruction, which say_original then does instead.
inline void(__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline std::uint32_t say_rest = where::say + 6;
__attribute__((naked, used)) inline void __cdecl say_original(const std::int32_t*, void*, int, const char*) {
    asm volatile("subl $0xE0, %%esp\n\tjmp *%0" : : "m"(say_rest));
}
inline void __cdecl say_hook(const std::int32_t* entity, void* target, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    say_original(entity, target, mode, text);
}
inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    constexpr std::uint8_t first[] = {0x81, 0xEC, 0xE0, 0, 0, 0};  // sub esp, 0xE0
    if (std::memcmp(reinterpret_cast<const void*>(where::say), first, sizeof first)) return false;
    say_listener = listener;
    hook_giving_chat(where::give_chat, where::give_chat_start);
    std::uint8_t jump[] = {0xE9, 0, 0, 0, 0, 0x90};
    const auto distance = reinterpret_cast<std::uint32_t>(&say_hook) - (where::say + 5);
    std::memcpy(jump + 1, &distance, sizeof distance);
    return write_code(where::say, jump, sizeof jump);
}

inline bool hook_log(void (*listener)(const char*)) {
    if (memory<std::uint8_t>(where::log_print_call) != 0xE8) return false;
    return hook_log_function(where::log_print_call + 5 + memory<std::int32_t>(where::log_print_call + 1), where::log_print_start, listener);
}
inline int log_time() { return memory<std::int32_t>(where::level_time); }
inline bool log_has_real_time() { return false; }

}  // namespace engine
