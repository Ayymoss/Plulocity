// Modern Warfare 2 with the IW4x client (iw4x.exe): where things are, and how to move a player.
// See common/engine-interface.md for what the shared code expects.
//
// Modern Warfare 3's engine a game earlier, but compiled for 64 bits, so there are other addresses and
// offsets for all the same steps. The structures and many of the addresses are named in the source of
// IW4x (github.com/iw4x/iw4x-client), which also changes some of the calls that are changed here.
// Those are looked up when it has, so that what it does still happens, after this.
#pragma once
#include <algorithm>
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

constexpr const char* game_name = "Modern Warfare 2 (IW4x)";

// 2 is someone coming back into their old slot.
enum client_state { cs_free = 0, cs_zombie = 1, cs_connected = 3, cs_loading = 4, cs_active = 5 };

constexpr std::uint32_t client_size = 0xA67B0;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x18;
constexpr std::uint32_t userinfo = 0x670;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x20E70, reliable_acknowledge = 0x20E74, reliable_sent = 0x20E78, message_acknowledge = 0x20E7C, gamestate_message = 0x20E80;
constexpr std::uint32_t entity = 0x212B8;  // end of that block
constexpr std::uint32_t name = 0x212C0, commands_from = 0x212D0;  // the last: when, by this server's clock, they may type again
constexpr std::uint32_t last_packet_time = 0x212D4, last_connect_time = 0x212D8, next_snapshot_time = 0x212DC, ping = 0x212E4;
constexpr std::uint32_t unsent_buffer = 0x212F8, fragment_buffer = 0x412F8;
constexpr std::uint32_t login = 0x41AF8;  // the player's id, as 16 hexadecimal digits
constexpr std::uint32_t script_id = 0x41B0A, is_bot = 0x41B0C, server_id = 0x41B10;
constexpr std::uint32_t stats = 0x41B14, stats_end = 0x43F28;  // with which parts have arrived, then the account's id
}  // namespace cl

namespace where {
constexpr std::uintptr_t clients = 0x14340CB10, slots = 0x14340CB08, time = 0x14340CB00, server_id = 0x1422CC508, is_running = 0x141BD7910;
constexpr std::uintptr_t level = 0x141864EA0, entities = 0x14650AF90, commands = 0x141BBA540;
constexpr std::uintptr_t dvar_find = 0x140283520, drop = 0x1402363F0, userinfo_changed = 0x140237DE0, map_state = 0x1402371B0, send_command = 0x14023B6D0;
constexpr std::uintptr_t new_script_id = 0x140223F60, free_script_id = 0x14023AC30, netchan_setup = 0x140205540, team_view_of = 0x14019CF10;
constexpr std::uintptr_t connect_call = 0x1402362C6, execute_call = 0x14023B498, execute = 0x1402365D0, typed_call = 0x140235672, frame_call = 0x14019EFB4;
constexpr std::uintptr_t migrate = 0x140234FE0, migration_calls[] = {0x140235EC6, 0x140236034};
constexpr std::uintptr_t function_call = 0x1401A734A, method_call = 0x1401A743A, register_function = 0x14021B210;
constexpr std::uintptr_t script_string = 0x1402289A0, script_add_string = 0x140227A00, script_add_integer = 0x140227840, server_commands = 0x141BBD618;
constexpr std::uintptr_t new_map_call = 0x140239910, text_new_map = 0x14039D188, text_transmit_error = 0x14039CF50;
// G_LogPrintf, where the client has a jump of its own, and what it reads the time from.
constexpr std::uintptr_t log_print = 0x14019D7C0, level_time = 0x141865268;
// Where "quit" shuts the server down, and the jump in there that leaves out telling everyone if there is no slot. See common/quit.h.
constexpr std::uintptr_t quit_call = 0x1401F586A, goodbye_jump = 0x140239557;
}  // namespace where

struct netadr { std::int32_t type; std::uint8_t ip[4]; std::uint16_t port; std::uint8_t rest[10]; };  // type 4 is a real address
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
    std::int32_t unsent_fragments, unsent_start, unsent_length;
    std::uint8_t* unsent_buffer;
    std::int32_t unsent_buffer_size;
};
static_assert(sizeof(netchan) == 0x58);

struct dvar {
    const char* name;
    std::uint32_t flags;
    std::uint8_t type, modified;
    union { std::int32_t integer; const char* string; bool enabled; float vector[4]; } current;
};
static_assert(offsetof(dvar, current) == 0x10);

struct typed_words { std::int32_t nesting, client[8], controller[8], count[8]; const char** words[8]; };

template <typename T> T& at(std::uintptr_t address) { return memory<T>(address); }
template <typename R, typename... A> R call(std::uintptr_t address, A... arguments) { return reinterpret_cast<R (*)(A...)>(address)(arguments...); }

inline std::uint8_t* client(int n) { return reinterpret_cast<std::uint8_t*>(where::clients + n * static_cast<std::uintptr_t>(client_size)); }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uintptr_t>(c) - where::clients) / client_size); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(where::level) + n * 0x3678; }
inline int score(int n) { return field<std::int32_t>(game_client(n), 0x3134); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), 0x311C) == 3; }

// Someone who came through a login. Not bots, nor whatever else has no address.
inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c) && chan(c).remote.type == 4; }
inline std::string player_id(std::uint8_t* c) {
    const auto* text = reinterpret_cast<const char*>(c + cl::login);
    return *text ? std::string(text, strnlen(text, 16)) : "0";
}


inline typed_words& typed() { return at<typed_words>(where::commands); }
inline int argc() { return typed().count[typed().nesting]; }
inline const char* argv(int n) { return n < argc() ? typed().words[typed().nesting][n] : ""; }
inline const char* dvar_text(const char* name) {
    return setting_text<std::uint8_t>(call<const dvar*>(where::dvar_find, name), offsetof(dvar, type), 0, offsetof(dvar, current), 16);
}

// Script function arguments and results. A missing or unsuitable argument ends the calling
// script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    const char* text = call<const char*>(where::script_string, static_cast<unsigned>(n));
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
inline void drop_client(std::uint8_t* c, const char* reason) { call<void>(where::drop, c, reason, true); }
inline void userinfo_changed(std::uint8_t* c) { call<void>(where::userinfo_changed, c); }
inline void send_map_state(std::uint8_t* c) { call<void>(where::map_state, c); }
// 1: may not be left out, as other commands are for someone who is still loading.
// U is what the game itself says chat with, V that of a team. The client does nothing for h, but has the text then, which
// is what an empty line is for.
inline void print(std::uint8_t* c, const std::string& text) {
    call<void>(where::send_command, c, 1, "%s", (text.empty() ? std::string("h \"\"") : "U \"\x15" + text + "\"").c_str());
}

// The only place SV_ExecuteClientMessage is called from. IW4x has its own function called
// there, so whatever is found is what gets called.
inline std::uintptr_t execute_message;
inline std::uintptr_t called_at(std::uintptr_t address) { return address + 5 + at<std::int32_t>(address + 1); }
inline void execute_client_message(void* message, std::uint8_t* c) { call<void>(execute_message, c, message); }

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(where::text_new_map), "loadingnewmap\n%s\n%s") && !std::strcmp(reinterpret_cast<const char*>(where::text_transmit_error), "EXE_TRANSMITERROR")
        && at<std::uint8_t>(where::connect_call) == 0xE8 && at<std::uint8_t>(where::execute_call) == 0xE8;
}

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x31345749;  // "IW41"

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
inline std::string player_id(const carried& p) {
    const auto* text = reinterpret_cast<const char*>(p.login);
    return *text ? std::string(text, strnlen(text, 16)) : "0";
}

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = 0x20EB4;
constexpr int command_count = 128, command_size = 0x408;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    p.identity[15] = p.login[16] = 0;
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

// The game has read a login, and checked whose key it is signed with, by the time it asks its scripts whether they want this player.
// Bots have addresses of another type. Whoever is handed over was let in at their last server, and goes around this.
inline std::uintptr_t connect_before;  // 0 until this is in place
inline const char* (*why_not)(const std::uint8_t* ip);
inline const char* connect_hook(int slot, int script_id) {
    const auto& from = chan(client(slot)).remote;
    if (from.type == 4) if (const char* const refusal = why_not(from.ip)) return refusal;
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
    field<std::uint8_t*>(c, cl::entity) = at<std::uint8_t*>(where::entities) + slot * 0x298;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const auto script_id = call<std::uint16_t>(where::new_script_id);
    field<std::uint16_t>(c, cl::script_id) = script_id;

    call<void>(where::netchan_setup, 1, &chan(c), p.remote, p.qport, c + cl::unsent_buffer, 0x20000, c + cl::fragment_buffer, 0x800);  // Netchan_Setup
    auto& n = chan(c);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::server_id) = p.server_id;

    // Whatever the engine's own connect path calls.
    const char* refusal = call<const char*>(own_connect(), slot, static_cast<int>(script_id));
    if (refusal) {
        call<void>(where::free_script_id, c);
        std::memset(c, 0, client_size);
    } else {
        // Whom they hear: with nothing known of who shares a console with them, only themself.
        field<int>(call<std::uint8_t*>(where::team_view_of, slot), 0x6C) = 1;
    }
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline void message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    execute_message = called_at(where::execute_call);
    return redirect_call(where::execute_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

inline const char* address_text(const netadr& a) {
    static char text[24];
    std::snprintf(text, sizeof text, "%u.%u.%u.%u:%u", a.ip[0], a.ip[1], a.ip[2], a.ip[3], static_cast<unsigned>((a.port << 8 | a.port >> 8) & 0xFFFF));
    return text;
}
// The status command is IW4x's own, and so is the function it prints addresses with. So while it runs,
// the players have their real ones. It neither sends nor receives anything.
struct console_command { console_command* next; const char* name; void (*function)(); };
inline const char* (*shown_address)(netadr);
inline void (*status_before)();
inline void status_hook() {
    static netadr kept[64];
    const int slots = std::min(max_clients(), 64);
    for (int i = 0; i < slots; ++i) {
        auto& remote = chan(client(i)).remote;
        kept[i] = remote;
        unsigned a, b, c, d, port;
        if (remote.type != 4 || std::sscanf(shown_address(kept[i]), "%u.%u.%u.%u:%u", &a, &b, &c, &d, &port) != 5) continue;
        const std::uint8_t ip[4] = {static_cast<std::uint8_t>(a), static_cast<std::uint8_t>(b), static_cast<std::uint8_t>(c), static_cast<std::uint8_t>(d)};
        std::memcpy(remote.ip, ip, sizeof ip);
        remote.port = static_cast<std::uint16_t>(port << 8 | port >> 8);
    }
    status_before();
    for (int i = 0; i < slots; ++i) chan(client(i)).remote = kept[i];
}
inline bool hook_status_addresses(const char* (*shown)(netadr)) {
    shown_address = shown;
    return true;
}
// Called in every frame, because IW4x only adds the command once a server starts.
inline void follow_status_command() {
    if (status_before || !shown_address) return;
    for (auto* c = at<console_command*>(where::server_commands); c; c = c->next)
        if (!std::strcmp(c->name, "status")) {
            status_before = c->function;
            c->function = &status_hook;
            return;
        }
}

// Chat, passed on by the hook for typed commands in agent.cpp: the engine has two copies of G_Say
// inside other functions, and IW4x changes both.
inline void (*say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline bool hook_chat(void (*listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    // Where one goes through all players, and where the other sends it to one of them.
    return hook_giving_chat<0>(0x140199CC2) && hook_giving_chat<1>(0x14019989F);
}

inline bool hook_log(void (*listener)(const char*)) { return hook_log_jump(where::log_print, listener); }
inline int log_time() { return memory<std::int32_t>(where::level_time); }
inline bool log_has_real_time() { return false; }

}  // namespace engine
