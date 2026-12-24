// Black Ops multiplayer (t5mp.exe, as shipped with Plutonium r5417): addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file.
//
// Servers people play on must run with -lan. Otherwise T5 receives through DemonWare's socket
// router, which only takes packets from clients that have greeted that one server.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "patch.h"
#include "plutonium.h"

namespace engine {

constexpr const char* game_name = "Black Ops multiplayer";
constexpr auto game = pluto::game::t5;

// 2 is someone coming back into their old slot.
enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 3, cs_loading = 4, cs_active = 5 };

constexpr std::uint32_t client_size = 0x7C2E8;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x10;
constexpr std::uint32_t userinfo = 0x718;  // start of the block that moves with the player
constexpr std::uint32_t command_text = 0xB18, commands = 0x4B1C;  // commands: pointer into the text, time, type
constexpr std::uint32_t reliable_sequence = 0x511C, reliable_acknowledge = 0x5120, reliable_sent = 0x5124, message_acknowledge = 0x5128, gamestate_message = 0x512C;
constexpr std::uint32_t entity = 0x556C;  // end of that block
constexpr std::uint32_t name = 0x5570;
constexpr std::uint32_t logged_id = 0x5598;  // who the game log and scripts say they are
constexpr std::uint32_t local_login = 0x575C, last_packet_time = 0x5760, last_connect_time = 0x5764, next_snapshot_time = 0x5768, last_snapshot = 0x576C;
constexpr std::uint32_t ping = 0x49D34, unsent_buffer = 0x49D44, fragment_buffer = 0x59D44;
constexpr std::uint32_t guid = 0x5A544, script_id = 0x5A548, is_bot = 0x5A550, server_id = 0x5A558;
constexpr std::uint32_t voice_flag = 0x5CE48;
constexpr std::uint32_t stats = 0x5CE49;  // with which parts have arrived, then the player's identity
constexpr std::uint32_t reserved_at = 0x7C2E0;
}  // namespace cl

struct netadr { std::uint8_t bytes[16]; };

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

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(0x372D11C) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - client(0)) / static_cast<std::ptrdiff_t>(client_size)); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(0x3443800) + n * 0x2A28; }
inline int score(int n) { return field<std::int32_t>(game_client(n), 0x2864); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x26E8) == 3; }

// Someone who came through a login. Not bots, nor the "democlient" that records matches,
// which only shows by having no address.
inline bool is_person(std::uint8_t* c) { return !field<int>(c, cl::is_bot) && chan(c).remote.bytes[0] != 0; }

constexpr const char* home_path_dvar = "fs_homepath";  // where it keeps its logs

inline int argc() { return at<std::int32_t>(0x355BE0C + at<std::int32_t>(0x355BD88) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(0x355BE2C + at<std::int32_t>(0x355BD88) * 4)[n] : ""; }
inline const char* dvar_text(const char* name) {
    auto* d = call<dvar*>(0x512F70, name);
    return d && d->current.string ? d->current.string : "";
}

// Script function arguments and results, for the server's scripts. A missing or unsuitable argument
// ends the calling script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(0x6A8160, n, 0);
    return text ? text : "";
}
inline void script_return(const char* text) { call<void>(0x68B8C0, text, 0); }
inline void script_return(int value) { call<void>(0x49F830, value, 0); }

inline int max_clients() { return at<dvar*>(0x35A0360)->current.integer; }
inline bool running() { return at<dvar*>(0x355E970) && at<dvar*>(0x355E970)->current.enabled && at<std::uint8_t*>(0x372D11C); }
inline std::int32_t& time() { return at<std::int32_t>(0x372D10C); }
inline std::int32_t& server_id() { return at<std::int32_t>(0x36BD368); }
inline const char* map_name() { return at<dvar*>(0x37499CC)->current.string; }
inline const char* gametype() { return at<dvar*>(0x37499C0)->current.string; }

// Client, reason, whether to tell them, whether to save their stats.
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(0x5A0DC0, c, reason, 1, 0); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(0x65A150, c); }
inline void send_map_state(std::uint8_t* c) { call<void>(0x4A1940, c); }
inline void print(std::uint8_t* c, const std::string& text) { call<void>(0x588B10, c, 0, "%s", ("e \"" + text + "\"").c_str()); }

// The only place SV_ExecuteClientMessage is called from. Plutonium has its own function
// called there, so whatever is found is what gets called.
constexpr std::uint32_t execute_message_call = 0x55B2A8;
inline std::uint32_t execute_message;
inline std::uint32_t called_at(std::uint32_t address) { return address + 5 + at<std::int32_t>(address + 1); }
inline void execute_client_message(void* message, std::uint8_t* c) { call<void>(execute_message, c, message); }

inline bool is_supported() {
    return at<std::uint8_t>(0x48B630) == 0xE8 && !std::strcmp(reinterpret_cast<const char*>(0xA464B0), "loadingnewmap\n%s\n%s")
        && !std::strcmp(reinterpret_cast<const char*>(0xA321EC), "Going from CS_FREE to CS_CONNECTED for %s (num %i guid %i)\n");
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x31433554;  // "T5C1"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::uint32_t old_client;  // where it was, as the commands in it point into it
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    // T5 asks for stats once, before the first map, so they come along.
    std::uint8_t stats[cl::reserved_at - cl::stats];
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
    field<std::int8_t>(c, cl::local_login) = -1;  // none
    call<void>(0x50F800, slot);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::stats, p.stats, sizeof p.stats);
    for (int i = 0; i < 128; ++i) {
        auto& text = field<std::uint32_t>(c, cl::commands + i * 12);
        if (text) text += reinterpret_cast<std::uint32_t>(c) - p.old_client;
    }
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(0x37195A8) + slot * at<std::uint32_t>(0x37195AC);
    field<int>(c, cl::guid) = p.guid;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = call<int>(0x5B8400, 0);
    field<int>(c, cl::script_id) = script_id;

    call<void>(0x547150, 1, &chan(c), p.remote, p.qport, c + cl::unsent_buffer, 0x10000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<std::uint8_t>(c, cl::voice_flag) = 1;
    field<int>(c, cl::server_id) = p.server_id;
    field<int>(c, cl::last_snapshot) = -1;

    // Whatever the engine's own connect path calls, which Plutonium wraps.
    const char* refusal = call<const char*>(called_at(0x48B630), slot, script_id);
    if (refusal) std::memset(c, 0, client_size);
    else if (auto& id = field<int>(c, cl::logged_id); !id) id = p.guid;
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

// NET_AdrToString, where the status command calls it for each player. There is another status
// command nearby, with teams, which is not the one admin tools use.
inline const char* address_text(netadr a) { return call<const char*>(0x49F970, a); }
inline bool hook_status_addresses(const char*(__cdecl* target)(netadr)) { return redirect_call(0x876242, 0x49F970, reinterpret_cast<const void*>(target)); }

// G_Say(entity, target, 0 all or 1 team, text), at both places the say commands call it.
inline void(__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void __cdecl say_hook(const std::int32_t* entity, void* target, int mode, const char* text) {
    say_listener(text, entity, mode == 1);
    call<void>(0x51BBD0, entity, target, mode, text);
}
inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    bool all = true;
    for (const auto address : {0x63DBE2u, 0x63DC2Au}) all &= redirect_call(address, 0x51BBD0, reinterpret_cast<const void*>(&say_hook));
    return all;
}

// ---- the front door ----

// What clients wrap their packets with, once this server has greeted them.
inline const std::uint8_t* session_id() { return &at<std::uint8_t>(0x295C9A4); }

}  // namespace engine
