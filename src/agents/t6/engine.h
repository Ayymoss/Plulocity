// Black Ops II multiplayer (t6mp.exe, as shipped with Plutonium r5417): addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file.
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

#include "patch.h"
#include "plutonium.h"

namespace engine {

constexpr const char* game_name = "Black Ops II multiplayer";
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
constexpr std::uint32_t name = 0x5590, clan = 0x55B0;
constexpr std::uint32_t local_login = 0x55E0, last_packet_time = 0x55E4, last_connect_time = 0x55E8, next_snapshot_time = 0x55EC, last_snapshot = 0x55F0;
constexpr std::uint32_t ping = 0x2F9F8, unsent_buffer = 0x2FA80, fragment_buffer = 0x3FA80;
constexpr std::uint32_t guid = 0x40280, script_id = 0x40284, is_bot = 0x4028C, server_id = 0x40290;
constexpr std::uint32_t stats = 0x40298;  // with which parts have arrived, then the player's identity
constexpr std::uint32_t voice_flag = 0x4E120;
}  // namespace cl

struct netadr { std::uint8_t ip[4]; std::uint16_t port; std::uint8_t pad[2]; std::int32_t type, local, handle; };  // type 4 is a real address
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

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(0x291C0C0) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(0x2366B80) + n * 0x57F8; }
inline int score(int n) { return field<std::int32_t>(game_client(n), 0x55C8); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x5410) == 3; }

// Someone who came through a login. Not bots, nor a "democlient", which only shows by having no address.
inline bool is_person(std::uint8_t* c) { return !field<int>(c, cl::is_bot) && chan(c).remote.type == 4; }

constexpr const char* home_path_dvar = "fs_homepath";  // where it keeps its logs

inline int argc() { return at<std::int32_t>(0x255DDCC + at<std::int32_t>(0x255DD48) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(0x255DDEC + at<std::int32_t>(0x255DD48) * 4)[n] : ""; }
inline int dvar_integer(std::uint32_t pointer) { return call<int>(0x44DFC0, at<dvar*>(pointer)); }
inline bool dvar_enabled(std::uint32_t pointer) { return at<dvar*>(pointer) && call<bool>(0x6226F0, at<dvar*>(pointer)); }
inline const char* dvar_text(const char* name) {
    auto* d = call<dvar*>(0x563A70, name);
    const char* text = d ? call<const char*>(0x6EAC80, d) : nullptr;
    return text ? text : "";
}

// Script function arguments and results, for the server's scripts. A missing or unsuitable argument
// ends the calling script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(0x67C6A0, n, 0);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(0x4F1650, text, 0); }
inline void script_return(int value) { call<void>(0x57AFF0, value, 0); }

inline int max_clients() { return dvar_integer(0x25E456C); }
inline bool running() { return at<std::uint8_t*>(0x291C0C0) && dvar_enabled(0x2562BC8); }
inline std::int32_t& time() { return at<std::int32_t>(0x291C0B0); }
inline std::int32_t& server_id() { return at<std::int32_t>(0x28E5F48); }
inline const char* map_name() { return dvar_text("mapname"); }
inline const char* gametype() { return dvar_text("g_gametype"); }

// Client, reason, whether to tell them.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(0x658610, c, reason, 1); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(0x401600, c); }
inline void send_map_state(std::uint8_t* c) { call<void>(0x694A90, c); }
inline void print(std::uint8_t* c, const std::string& text) { call<void>(0x594050, c, 0, "%s", ("O \"" + text + "\"").c_str()); }

// The only place SV_ExecuteClientMessage is called from. Plutonium has its own function
// called there, so whatever is found is what gets called.
constexpr std::uint32_t execute_message_call = 0x406811;
inline std::uint32_t execute_message;
inline std::uint32_t called_at(std::uint32_t address) { return address + 5 + at<std::int32_t>(address + 1); }
inline void execute_client_message(void* message, std::uint8_t* c) { call<void>(execute_message, c, message); }

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(0xC47030), "loadingnewmap\n%s\n%s") && !std::strcmp(reinterpret_cast<const char*>(0xC408C0), "error\nEXE_ERR_QPORT")
        && at<std::uint8_t>(0x67107F) == 0xE8 && at<std::uint8_t>(execute_message_call) == 0xE8;
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x31433654;  // "T6C1"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::uint32_t old_client;  // where it was, as the commands in it point into it
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t identity[cl::local_login - cl::name];  // name, clan and account
    // Stats are asked for once, before the first map, so they come along.
    std::uint8_t stats[client_size - cl::stats];
};

inline void save(std::uint8_t* c, carried& p) {
    const auto& n = chan(c);
    p.outgoing_sequence = n.outgoing_sequence;
    p.incoming_sequence = n.incoming_sequence;
    p.dropped = n.dropped;
    p.qport = n.qport;
    p.server_id = field<int>(c, cl::server_id);
    p.guid = field<int>(c, cl::guid);
    p.old_client = reinterpret_cast<std::uint32_t>(c);
    p.remote = n.remote;
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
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
    call<void>(0x695F70, slot);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::name, p.identity, sizeof p.identity);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    for (int i = 0; i < 128; ++i) {
        auto& text = field<std::uint32_t>(c, cl::commands + i * 12);
        if (text) text += reinterpret_cast<std::uint32_t>(c) - p.old_client;
    }
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(0x28EFD98) + slot * at<std::uint32_t>(0x28EFD9C);
    field<int>(c, cl::guid) = p.guid;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = call<int>(0x5B98F0, 0);
    field<int>(c, cl::script_id) = script_id;

    call<void>(0x48C0F0, 4, &chan(c), p.remote, p.qport, c + cl::unsent_buffer, 0x10000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::voice_flag) = 1;
    field<int>(c, cl::server_id) = p.server_id;
    field<int>(c, cl::last_snapshot) = -1;
    at<std::uint64_t>(0x29287B0 + slot * 8) = 0;  // nobody is expected in this slot

    // Whatever the engine's own connect path calls, which Plutonium wraps.
    const char* refusal = call<const char*>(called_at(0x67107F), slot, script_id);
    if (refusal) std::memset(c, 0, client_size);
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline void __cdecl message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    execute_message = called_at(execute_message_call);
    return redirect_call(execute_message_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

// NET_AdrToString. Plutonium has its own status command, which calls it through a pointer.
inline const char* address_text(netadr a) { return call<const char*>(0x5287D0, a); }
inline const char*(__cdecl* status_target)(netadr);
inline bool hook_status_addresses(const char*(__cdecl* target)(netadr)) {
    constexpr std::uint32_t load = 0x12B76204;  // mov edx, [pointer]
    if (at<std::uint16_t>(load) != 0x158B || at<std::uint32_t>(load + 2) != 0x1261D380) return false;
    status_target = target;
    const auto pointer = reinterpret_cast<std::uint32_t>(&status_target);
    return write_code(load + 2, &pointer, sizeof pointer);
}

// G_Say(entity, target, 0 all or 1 team, text), at both places the say commands call it.
inline void(__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void __cdecl say_hook(const std::int32_t* entity, void* target, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    call<void>(0x6A7A40, entity, target, mode, text);
}
inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    bool all = true;
    for (const auto address : {0x47E618u, 0x47E65Fu}) all &= redirect_call(address, 0x6A7A40, reinterpret_cast<const void*>(&say_hook));
    return all;
}

}  // namespace engine
