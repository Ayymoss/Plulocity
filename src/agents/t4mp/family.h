// What World at War multiplayer and zombies share. They are separate programs built from one
// engine: the same functions and layouts at other addresses. Each has an engine.h that
// defines the addresses and offsets, then includes this.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "../common/chat_hook.h"
#include "../common/log_hook.h"
#include "../common/patch.h"
#include "../common/plutonium.h"
#include "../common/settings.h"

namespace engine {

constexpr auto game = pluto::game::t4;

enum client_state { cs_free, cs_zombie, cs_connected, cs_loading, cs_active };

struct netadr { std::uint8_t bytes[24]; };

// Whether it is from inside the server: a bot (type 0) or its own player (2). What comes over the network never has these.
inline bool is_inside(const netadr& a) { std::int32_t type; std::memcpy(&type, a.bytes, sizeof type); return type == 0 || type == 2; }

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
    std::uint8_t header[0x10];
    union { std::int32_t integer; const char* string; bool enabled; } current;
};

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }

inline std::uint8_t* client(int n) { return reinterpret_cast<std::uint8_t*>(address::clients + n * client_size); }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uint32_t>(c) - address::clients) / client_size); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(address::game_clients) + n * gc::size; }
// What the scoreboard and the status command show.
inline int score(int n) { return field<std::int32_t>(game_client(n), gc::score); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), gc::session_state) == 3; }

// Someone who came through a login, as opposed to a bot.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c); }
inline std::string player_id(std::uint8_t* c) { return std::to_string(field<int>(c, cl::guid)); }


inline int max_clients() { return at<dvar*>(address::sv_maxclients)->current.integer; }
inline bool running() { return at<dvar*>(address::sv_running) && at<dvar*>(address::sv_running)->current.enabled; }
inline std::int32_t& time() { return at<std::int32_t>(address::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(address::server_id); }
inline int maps_played() { return server_id() >> 4; }
inline const char* gametype() { return at<dvar*>(address::g_gametype)->current.string; }

inline const char* dvar_text(const char* name) {
    return setting_text<std::uint8_t>(reinterpret_cast<dvar*(__cdecl*)(const char*)>(address::find_dvar)(name), 0xA, 0, offsetof(dvar, current), 16);
}
inline const char* map_name() { return dvar_text("mapname"); }

inline int argc() { return at<std::int32_t>(address::command_argc + at<std::int32_t>(address::command_nesting) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(address::command_argv + at<std::int32_t>(address::command_nesting) * 4)[n] : ""; }

// ---- engine functions ----
//
// Some arguments go in registers, hence the assembly.

#define T4_CLOBBERS "memory", "cc", "xmm0", "xmm1", "xmm2", "xmm3", "xmm4", "xmm5", "xmm6", "xmm7"

// One argument in eax and one on the stack, which is how most of them are.
inline std::uint32_t call_eax_stack(std::uint32_t function, std::uint32_t eax, std::uint32_t argument) {
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(argument), "+d"(function) : : "ebx", "esi", "edi", T4_CLOBBERS);
    return eax;
}

inline void drop_client(std::uint8_t* c, const char* reason) {
    call_eax_stack(address::drop_client, reinterpret_cast<std::uint32_t>(c), reinterpret_cast<std::uint32_t>(reason));
}

inline void userinfo_changed(std::uint8_t* c) {
    std::uint32_t eax = address::userinfo_changed, ecx, edx;
    asm volatile("call *%%eax" : "+a"(eax), "=c"(ecx), "=d"(edx) : "S"(c) : "ebx", "edi", T4_CLOBBERS);
}

inline void send_command(std::uint8_t* c, const char* text) {
    std::uint32_t eax = reinterpret_cast<std::uint32_t>(c), ecx = reinterpret_cast<std::uint32_t>(text), edx = address::send_command;
    static const char format[] = "%s";
    asm volatile("pushl %%ecx\n\tpushl %%esi\n\tpushl $1\n\tcall *%%edx\n\taddl $12, %%esp"
                 : "+a"(eax), "+c"(ecx), "+d"(edx) : "S"(format) : "ebx", "edi", T4_CLOBBERS);
}
inline void print(std::uint8_t* c, const std::string& text) {
    const std::string prefix = text.empty() ? "e \"" : "h \"\x15";  // a notice, which shows nothing if it is empty, or chat
    send_command(c, (prefix + text + "\"").c_str());
}

// SV_SendClientGameState.
inline void send_map_state(std::uint8_t* c) { reinterpret_cast<void(__cdecl*)(std::uint8_t*)>(address::send_map_state)(c); }

// An id for the player in the game scripts, not attached to anything yet.
inline std::int32_t new_script_id() {
    std::uint32_t eax = 0, ecx, edx = address::alloc_script_id;
    asm volatile("call *%%edx" : "+a"(eax), "=c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
    const auto id = static_cast<script_variable::id>(eax);
    const auto variable = script_variable::first + id * script_variable::size;
    at<std::uint32_t>(variable + script_variable::type) = 0x74;
    for (const auto link : script_variable::links) at<std::uint16_t>(variable + link) = 0;
    return static_cast<std::int32_t>(id);
}

inline std::uint32_t called_at(std::uint32_t address) { return address + 5 + at<std::int32_t>(address + 1); }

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
constexpr char login_id[] = "xuid";  // what a login calls the account
constexpr int login_base = 16;
constexpr std::uint32_t login_upper = 0;  // servers only use the lower half

// Script function arguments and results. A missing or unsuitable argument ends the calling
// script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const auto text = call_eax_stack(address::script_get_string, 0, static_cast<std::uint32_t>(n));
    return text ? reinterpret_cast<const char*>(at<std::uint32_t>(address::script_strings) + text * 12 + 4) : "";
}
inline void script_return(const char* text) { call_eax_stack(address::script_add_string, 0, reinterpret_cast<std::uint32_t>(text)); }
inline void script_return(int value) { call_eax_stack(address::script_add_int, 0, static_cast<std::uint32_t>(value)); }

inline bool is_supported() {
    return at<std::uint8_t>(address::client_connect_call) == 0xE8 && !std::strcmp(reinterpret_cast<const char*>(address::change_map_text), "loadingnewmap\n%s\n%s");
}

// ---- moving a player ----

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::uint8_t remote[24];
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t identity[client_size - cl::identity];
};

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) { return std::to_string(p.guid); }

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 128, command_size = cl::command_bytes;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    // Two texts with who they are, wherever the game has them.
    for (const auto at : cl::texts) p.identity[at + 32 - cl::identity] = 0;
    if (std::int32_t type; std::memcpy(&type, p.remote, sizeof type), type != 4 || !is_qport(p.qport)) return "the copy's address is wrong";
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
    std::memcpy(p.remote, &n.remote, sizeof p.remote);
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    std::memcpy(p.identity, c + cl::identity, sizeof p.identity);
}

// Mirrors the engine's connect path from the point where the login has been accepted.
// Returns why the game refused, or null.
//
// For a rescue, the copy is a few seconds older than what the client last saw, and the
// proxy supplies how far it had got: "<next message number>,<last command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* c = client(slot);
    std::memset(c, 0, client_size);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::identity, p.identity, sizeof p.identity);
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(address::entities) + slot * at<std::uint32_t>(address::entity_size);
    field<int>(c, cl::guid) = p.guid;
    field<int>(c, cl::server_id) = p.server_id;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = new_script_id();
    field<int>(c, cl::script_id) = script_id;

    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    n.socket = 1;
    n.qport = p.qport;
    std::memcpy(&n.remote, p.remote, sizeof n.remote);
    n.unsent_buffer = c + cl::unsent_buffer;
    n.unsent_buffer_size = 0x20000;
    n.fragment_buffer = c + cl::fragment_buffer;
    n.fragment_buffer_size = 0x800;
    field<std::uint8_t>(c, cl::voice_flag) = 1;

    const char* refusal = connect(slot, script_id);
    if (refusal) std::memset(c, 0, client_size);
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
extern "C" void message_hook();  // the game's own: calls message_target(message, client)

inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    return redirect_call(address::execute_message_call, address::execute_message, reinterpret_cast<const void*>(&message_hook));
}

// NET_AdrToString.
inline const char* address_text(netadr a) { return reinterpret_cast<const char*(__cdecl*)(netadr)>(address::address_text)(a); }

using address_function = const char*(__cdecl*)(netadr);
inline bool hook_status_addresses(address_function target) {
    bool all = true;
    for (const auto call : address::status_address_calls) all &= redirect_call(call, address::address_text, reinterpret_cast<const void*>(target));
    return all;
}

// The entity starts with its number, which for players is the slot.
inline void (__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline const std::uint32_t say_target = address::say;
extern "C" void say_hook();  // the game's own: calls say_listener, then goes on to say_target

inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    hook_giving_chat(address::give_chat, address::give_chat_start);
    bool all = true;
    for (const auto call : address::say_calls) all &= redirect_call(call, address::say, reinterpret_cast<const void*>(&say_hook));
    return all;
}

// ClientCommand, which gets whatever someone types, at the only place it is called from.
inline bool(__cdecl* typed_listener)(int slot);
inline std::uint32_t act_on_typed;
inline void __cdecl typed_hook(int slot) { if (!typed_listener(slot)) reinterpret_cast<void(__cdecl*)(int)>(act_on_typed)(slot); }
inline bool hook_typed(bool(__cdecl* listener)(int)) {
    typed_listener = listener;
    act_on_typed = address::typed_call + 5 + at<std::int32_t>(address::typed_call + 1);
    return at<std::uint8_t>(address::typed_call) == 0xE8 && redirect_call(address::typed_call, act_on_typed, reinterpret_cast<const void*>(&typed_hook));
}

inline bool hook_log(void (*listener)(const char*)) { return hook_log_function(address::log_print, address::log_print_start, listener); }
inline int log_time() { return at<std::int32_t>(address::level_time); }

}  // namespace engine
