// What Call of Duty and United Offensive share: one engine, built twice for 32-bit Linux without optimising, so everything
// is called in the plain way. Each has an engine.h with the addresses and offsets, which then includes this.
//
// The game itself is a library that is loaded again for every map. Whatever is changed in there has to be changed again.
#pragma once
#include <dlfcn.h>

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "../common/chat_hook.h"
#include "../common/log_hook.h"
#include "../common/no_mod.h"
#include "../common/patch.h"
#include "../common/plutonium.h"

namespace engine {

enum client_state { cs_free, cs_zombie, cs_connected, cs_loading, cs_active };

struct netadr {
    std::int32_t type;  // 4 is IP, and 0 a bot
    std::uint8_t ip[4], ipx[10];
    std::uint16_t port;
};
static_assert(sizeof(netadr) == 20);

struct netchan {
    std::int32_t socket, dropped;
    netadr remote;
    std::int32_t qport, incoming_sequence, outgoing_sequence, fragment_sequence, fragment_length;
    std::uint8_t fragment_buffer[message_size];
    std::int32_t unsent_fragments, unsent_start, unsent_length;
    std::uint8_t unsent_buffer[message_size];
    void* profile;
};
static_assert(sizeof(netchan) == 0x40 + 2 * message_size);

struct cvar { const char *name, *string, *reset, *latched; std::int32_t flags, modified, count; float value; std::int32_t integer; };

template <typename T> T& at(std::uint32_t address) { return memory<T>(address); }
template <typename Result = void, typename... Arguments> Result call(std::uint32_t function, Arguments... arguments) {
    return reinterpret_cast<Result (*)(Arguments...)>(function)(arguments...);
}

inline std::uint8_t* client(int n) { return at<std::uint8_t*>(address::clients) + n * client_size; }
inline int slot_of(const std::uint8_t* c) { return static_cast<int>((c - at<std::uint8_t*>(address::clients)) / client_size); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the proxy knows them by, from their packets.
inline std::int64_t connection_id(std::uint8_t* c) { return chan(c).qport; }

inline std::uint8_t* game_client(int n) { return at<std::uint8_t*>(address::game_clients) + n * at<std::int32_t>(address::game_client_size); }
inline int score(int n) { return field<std::int32_t>(game_client(n), gc::score); }
// 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return field<std::int32_t>(game_client(n), gc::session_state) == 3; }

inline bool is_bot(std::uint8_t* c) { return field<int>(c, cl::is_bot) != 0 || !chan(c).remote.type; }
inline bool is_person(std::uint8_t* c) { return !is_bot(c); }
inline std::string player_id(std::uint8_t* c) { return std::to_string(field<int>(c, cl::guid)); }

inline int max_clients() { const auto* const v = at<cvar*>(address::sv_maxclients); return v && at<void*>(address::clients) ? v->integer : 0; }
inline bool running() { const auto* const v = at<cvar*>(address::sv_running); return v && v->integer && at<int>(address::server_state) == 2; }
inline std::int32_t& time() { return at<std::int32_t>(address::time); }
inline std::int32_t& server_id() { return at<std::int32_t>(address::server_id); }
inline int maps_played() { return server_id() >> 4; }

inline const char* dvar_text(const char* name) { return call<const char*>(address::variable_text, name); }
inline const char* gametype() { return dvar_text("g_gametype"); }
inline const char* map_name() { return dvar_text("mapname"); }

inline int argc() { return call<int>(address::command_argc); }
inline const char* argv(int n) { return call<const char*>(address::command_argv, n); }

// ---- engine functions ----

inline void drop_client(std::uint8_t* c, const char* reason) { call(address::drop_client, c, reason); }
inline void userinfo_changed(std::uint8_t* c) { call(address::userinfo_changed, c); }
inline void send_map_state(std::uint8_t* c) { call(address::send_map_state, c); }
inline void execute_client_message(void* message, std::uint8_t* c) { call(address::execute_message, c, message); }

inline void print(std::uint8_t* c, const std::string& text) {
    const std::string line = (text.empty() ? "e \"" : "h \"\x15") + text + "\"";  // a notice, which shows nothing if it is empty, or chat
    // the last but one: 1 for what must arrive, also while they load
    reinterpret_cast<void (*)(std::uint8_t*, int, const char*, ...)>(address::send_command)(c, 1, "%s", line.c_str());
}

enum game_call { game_client_connect = 4, game_client_command = 8 };
inline void* game() { return at<void*>(address::game); }
inline void* library() { return game() ? *reinterpret_cast<void**>(static_cast<std::uint8_t*>(game()) + 0x88) : nullptr; }

inline bool is_supported() {
    return !std::strcmp(reinterpret_cast<const char*>(address::change_map_text), "loadingnewmap\n%s\n%s") && at<std::uint8_t>(address::frame_call) == 0xE8;
}

// ---- moving a player ----

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    netadr remote;
    std::uint8_t connection[cl::entity - cl::userinfo];
    char punkbuster_id[33], unused[3];
};

inline std::int64_t connection_id(const carried& p) { return p.qport; }
inline std::string player_id(const carried& p) { return std::to_string(p.guid); }

// For copied.h: how many commands are kept, of what size, and where the last one that the player typed is.
constexpr std::uint32_t copied_from = cl::userinfo, last_text = cl::entity - 0x400;
constexpr int command_count = 64, command_size = 0x408;
constexpr bool counts_their_messages = true;
template <typename F> bool goes_on_with_rest(const carried&, long long&, long long&, F) { return true; }  // has no more
inline const char* check_rest(carried& p) {
    p.punkbuster_id[sizeof p.punkbuster_id - 1] = 0;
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
    p.guid = field<int>(c, cl::guid);
    p.remote = n.remote;
    std::memcpy(p.connection, c + cl::userinfo, sizeof p.connection);
    std::memcpy(p.punkbuster_id, c + cl::punkbuster_id, sizeof p.punkbuster_id);
}

// Mirrors SV_DirectConnect from the point where the login has been accepted. Returns why the game refused, or null.
//
// For a rescue, the copy is a few seconds older than what the client last saw, and the
// proxy supplies how far it had got: "<next message number>,<last command received>".
inline const char* restore(int slot, const carried& p, const char* progress) {
    int next_message = 0, last_command = 0;
    const bool rescue = std::sscanf(progress, "%d,%d", &next_message, &last_command) == 2;
    auto* const c = client(slot);
    std::memset(c, 0, client_size);
    std::memcpy(c + cl::userinfo, p.connection, sizeof p.connection);
    std::memcpy(c + cl::punkbuster_id, p.punkbuster_id, sizeof p.punkbuster_id);
    field<int>(c, cl::guid) = p.guid;
    field<void*>(c, cl::entity) = call<void*>(address::entity_of, slot);
    const auto script_id = call<std::uint16_t>(address::new_script_id);
    field<std::uint16_t>(c, cl::script_id) = script_id;

    if (rescue) for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge}) field<int>(c, offset) = last_command;
    // Or it takes commands for some that were never sent, which it may leave out.
    field<int>(c, cl::reliable_sent) = field<int>(c, cl::reliable_sequence);

    auto& n = chan(c);
    call(address::set_up_channel, 1, &n, p.remote, p.qport);
    n.outgoing_sequence = rescue ? next_message : p.outgoing_sequence;
    n.incoming_sequence = p.incoming_sequence;
    n.dropped = p.dropped;
    field<int>(c, cl::server_id) = p.server_id;

    const char* const refusal = call<const char*>(address::call_game, game(), static_cast<int>(game_client_connect), slot, static_cast<int>(script_id));
    if (refusal) {
        call(address::free_script_id, c);
        std::memset(c, 0, client_size);
    }
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);
inline void message_hook(std::uint8_t* c, void* message) { message_target(message, c); }
inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    return redirect_call(address::execute_message_call, address::execute_message, reinterpret_cast<const void*>(&message_hook));
}

inline const char* address_text(netadr a) { return call<const char*>(address::address_text, a); }
using address_function = const char* (*)(netadr);
inline bool hook_status_addresses(address_function target) {
    return redirect_call(address::status_address_call, address::address_text, reinterpret_cast<const void*>(target));
}

// ---- in the game's library ----

inline void (*say_listener)(const char* text, const std::int32_t* entity, int to_team);
inline void (*say_before)(const std::int32_t*, const std::int32_t*, int, const char*);
// To one player only (2) is not chat, and to a squad (3) is as good as to a team.
inline void say_hook(const std::int32_t* entity, const std::int32_t* to, int mode, const char* text) {
    if (mode != 2) say_listener(text, entity, mode != 0);
    say_before(entity, to, mode, text);
}
inline bool hook_chat(void (*listener)(const char*, const std::int32_t*, int)) { say_listener = listener; return true; }
inline bool hook_log(void (*listener)(const char*)) { log_listener = listener; return true; }

inline const std::int32_t* level_time;
inline int log_time() { return level_time ? *level_time : 0; }
inline bool log_has_real_time() { return false; }

inline struct { const char* (*text)(int); void (*add_text)(const char*); void (*add_number)(int); } script;
inline const char* script_argument(int n) { return script.text(n); }
inline void script_return(const char* text) { script.add_text(text); }
inline void script_return(int value) { script.add_number(value); }

// The library is loaded anew for every map.
inline struct { int (*load)(const char*); int (*find)(const char*, const char*); std::uint16_t (*run)(int, int); void (*let_go)(std::uint16_t); void (*end_load)(); void (*start_mode)(); } runner;
inline void (*on_scripts_load)();
inline void (*on_mode_start)();
inline void end_load_hook() { on_scripts_load(); runner.end_load(); }
inline void start_mode_hook() { on_mode_start(); runner.start_mode(); }
inline int find_init(const char* script) { return runner.load(script) ? runner.find(script, "init") : 0; }
inline void run_init(int at) { runner.let_go(runner.run(at, 0)); }
inline bool hook_script_runs(void* loaded) {
    const auto find = [&](const char* name) { return reinterpret_cast<std::uintptr_t>(dlsym(loaded, name)); };
    const auto base = find("GScr_LoadScripts") - load_scripts;
    runner = {reinterpret_cast<int (*)(const char*)>(find("Scr_LoadScript")), reinterpret_cast<int (*)(const char*, const char*)>(find("Scr_GetFunctionHandle")), reinterpret_cast<std::uint16_t (*)(int, int)>(find("Scr_ExecThread")),
              reinterpret_cast<void (*)(std::uint16_t)>(find("Scr_FreeThread")), reinterpret_cast<void (*)()>(find("Scr_EndLoadScripts")), reinterpret_cast<void (*)()>(find("Scr_StartupGameType"))};
    if (base == 0u - load_scripts || !runner.load || !runner.find || !runner.run || !runner.let_go || !runner.end_load || !runner.start_mode) return false;
    const auto take = [&](std::uint32_t call, const void* ours) {
        const auto at_call = base + call;
        return at<std::uint8_t>(at_call) == 0xE8 && redirect_call(at_call, at_call + 5 + at<std::int32_t>(at_call + 1), ours);
    };
    return take(end_load_call, reinterpret_cast<const void*>(&end_load_hook)) & take(start_mode_call, reinterpret_cast<const void*>(&start_mode_hook));
}

// Right after it was loaded, and before it has begun. False if something is not as expected.
inline bool enter_library(void* loaded) {
    const auto find = [&](const char* name) { return reinterpret_cast<std::uintptr_t>(dlsym(loaded, name)); };
    constexpr std::uint8_t log_start[] = {0x55, 0x89, 0xE5, 0x53, 0x81, 0xEC, 0x44, 0x08, 0, 0}, say_start[] = {0x55, 0x89, 0xE5, 0x53, 0x81, 0xEC, 0x44, 0x02, 0, 0};
    script = {reinterpret_cast<const char* (*)(int)>(find("Scr_GetString")), reinterpret_cast<void (*)(const char*)>(find("Scr_AddString")), reinterpret_cast<void (*)(int)>(find("Scr_AddInt"))};
    const auto level = find("level"), log = find("G_LogPrintf"), say = find("G_Say");
    level_time = level ? reinterpret_cast<const std::int32_t*>(level + log_time_offset) : nullptr;
    if (!level || !log || !say || !script.text || !script.add_text || !script.add_number) return false;
    log_before = reinterpret_cast<decltype(log_before)>(replace_function(log, reinterpret_cast<const void*>(&log_hook), log_start, sizeof log_start));
    say_before = reinterpret_cast<decltype(say_before)>(replace_function(say, reinterpret_cast<const void*>(&say_hook), say_start, sizeof say_start));
    hook_giving_chat(say + 0x6D9);  // where it goes through all players, in both games
    return log_before && say_before;
}

}  // namespace engine
