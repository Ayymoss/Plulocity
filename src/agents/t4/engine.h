// World at War multiplayer (t4mp.exe, sha256 943bb930...) addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file.
#pragma once
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "patch.h"
#include "plutonium.h"

namespace engine {

enum client_state { cs_free, cs_zombie, cs_connected, cs_loading, cs_active };

constexpr std::uint32_t client_size = 0xBA0B8;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x10;
constexpr std::uint32_t userinfo = 0x6EC;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x20EEC, reliable_acknowledge = 0x20EF0, reliable_sent = 0x20EF4, message_acknowledge = 0x20EF8, gamestate_message = 0x20EFC;
constexpr std::uint32_t entity = 0x21334;  // end of that block
constexpr std::uint32_t name = 0x21338;
constexpr std::uint32_t last_packet_time = 0x2151C, last_connect_time = 0x21520, next_snapshot_time = 0x21524, ping = 0x94F2C;
constexpr std::uint32_t unsent_buffer = 0x94F3C, fragment_buffer = 0xB4F3C;
constexpr std::uint32_t guid = 0xB573C, script_id = 0xB5740, is_bot = 0xB5744, server_id = 0xB5748;
constexpr std::uint32_t voice_flag = 0xB8058;
constexpr std::uint32_t identity = 0xBA05A;  // identity strings and ids, to end of struct
}  // namespace cl

struct netadr { std::uint8_t bytes[24]; };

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

inline std::uint8_t* client(int n) { return reinterpret_cast<std::uint8_t*>(0x28C7B10 + n * client_size); }
template <typename T> T& field(std::uint8_t* c, std::uint32_t offset) { return *reinterpret_cast<T*>(c + offset); }
inline netchan& chan(std::uint8_t* c) { return field<netchan>(c, cl::netchan); }
// What the scoreboard and the status command show.
inline int score(int n) { return at<std::int32_t>(at<std::uint32_t>(0x21F1178) + n * 0x3C68 + 0x39C0); }
// As the game scripts set it. 3 is intermission: the final scoreboard.
inline bool in_intermission(int n) { return at<std::int32_t>(at<std::uint32_t>(0x21F1178) + n * 0x3C68 + 0x39AC) == 3; }
inline int max_clients() { return at<dvar*>(0x23C3AA8)->current.integer; }
inline bool running() { return at<dvar*>(0x2269350) && at<dvar*>(0x2269350)->current.enabled; }
inline std::int32_t& time() { return at<std::int32_t>(0x28C7B04); }
inline std::int32_t& server_id() { return at<std::int32_t>(0x113683A0); }
inline const char* gametype() { return at<dvar*>(0x23C3AD8)->current.string; }

inline const char* dvar_text(const char* name) {
    auto* d = reinterpret_cast<dvar*(__cdecl*)(const char*)>(0x5C4170)(name);
    return d && d->current.string ? d->current.string : "";
}
inline const char* map_name() { return dvar_text("mapname"); }

// Someone who came through a login, as opposed to a bot.
inline bool is_person(std::uint8_t* c) { return !field<int>(c, cl::is_bot); }

constexpr const char* home_path_dvar = "fs_localAppData";  // where it keeps its logs

inline int argc() { return at<std::int32_t>(0x22469F4 + at<std::int32_t>(0x22469B0) * 4); }
inline const char* argv(int n) { return n < argc() ? at<const char**>(0x2246A14 + at<std::int32_t>(0x22469B0) * 4)[n] : ""; }

#define T4_CLOBBERS "memory", "cc", "xmm0", "xmm1", "xmm2", "xmm3", "xmm4", "xmm5", "xmm6", "xmm7"

// The engine passes some arguments in registers, hence the assembly.
inline void drop_client(std::uint8_t* c, const char* reason) {
    std::uint32_t eax = reinterpret_cast<std::uint32_t>(c), ecx = reinterpret_cast<std::uint32_t>(reason), edx = 0x576FD0;
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
}

inline void userinfo_changed(std::uint8_t* c) {
    std::uint32_t eax = 0x5786D0, ecx, edx;
    asm volatile("call *%%eax" : "+a"(eax), "=c"(ecx), "=d"(edx) : "S"(c) : "ebx", "edi", T4_CLOBBERS);
}

inline std::int32_t alloc_script_id() {
    std::uint32_t eax = 0, ecx, edx = 0x64B470;
    asm volatile("call *%%edx" : "+a"(eax), "=c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
    return static_cast<std::int32_t>(eax);
}

// NET_AdrToString, and where the status and teamstatus commands call it for each player.
inline const char* address_text(netadr a) { return reinterpret_cast<const char*(__cdecl*)(netadr)>(0x56E5A0)(a); }
constexpr std::uint32_t status_address_calls[] = {0x574478, 0x5747BE};

// SV_ExecuteClientMessage and the only place it is called from.
constexpr std::uint32_t execute_message = 0x579170, execute_message_call = 0x57ECD8;

// G_Say, with the text in eax and the entity and 0, or 1 for team chat, on the stack.
// These are its calls for "say" and "say_team".
constexpr std::uint32_t say = 0x4F0310, say_calls[] = {0x4F15B0, 0x4F0514};

// SV_SendClientGameState. Asks for the client's stats first if it has none.
inline void send_map_state(std::uint8_t* c) { reinterpret_cast<void(__cdecl*)(std::uint8_t*)>(0x577210)(c); }

inline void execute_client_message(void* message, std::uint8_t* c) {
    std::uint32_t eax = reinterpret_cast<std::uint32_t>(message), ecx = reinterpret_cast<std::uint32_t>(c), edx = execute_message;
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
}

// Calls whatever the engine's own connect path calls, which Plutonium wraps.
inline const char* client_connect(int n, std::int32_t script_id) {
    const auto target = 0x576CB2 + 5 + at<std::int32_t>(0x576CB3);
    return reinterpret_cast<const char*(__cdecl*)(int, std::int32_t)>(target)(n, script_id);
}

// Script function arguments and results. A missing or unsuitable argument ends the calling
// script with an error, by a long jump: have no C++ objects alive when asking for one.
inline const char* script_argument(int n) {
    std::uint32_t eax = 0, ecx = static_cast<std::uint32_t>(n), edx = 0x656350;
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
    return eax ? reinterpret_cast<const char*>(at<std::uint32_t>(0xF66B3B8) + eax * 12 + 4) : "";
}

inline void script_return(const char* text) {
    std::uint32_t eax = 0, ecx = reinterpret_cast<std::uint32_t>(text), edx = 0x656BD0;
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
}

inline void script_return(int value) {
    std::uint32_t eax = 0, ecx = static_cast<std::uint32_t>(value), edx = 0x656A10;
    asm volatile("pushl %%ecx\n\tcall *%%edx\n\taddl $4, %%esp" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
}

inline void send_command(std::uint8_t* c, const char* text) {
    std::uint32_t eax = reinterpret_cast<std::uint32_t>(c), ecx = reinterpret_cast<std::uint32_t>(text), edx = 0x57D690;
    static const char format[] = "%s";
    asm volatile("pushl %%ecx\n\tpushl %%esi\n\tpushl $1\n\tcall *%%edx\n\taddl $12, %%esp"
                 : "+a"(eax), "+c"(ecx), "+d"(edx) : "S"(format) : "ebx", "edi", T4_CLOBBERS);
}

// ---- for the shared code ----

constexpr const char* game_name = "World at War multiplayer";
constexpr auto game = pluto::game::t4;

// SP and MP share a game id; every address here is for the MP binary.
inline bool is_supported() {
    return at<std::uint8_t>(0x576CB2) == 0xE8 && !std::strcmp(reinterpret_cast<const char*>(0x873D9C), "loadingnewmap\n%s\n%s");
}

inline int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uint32_t>(c) - 0x28C7B10) / client_size); }

inline void print(std::uint8_t* c, const std::string& text) { send_command(c, ("e \"" + text + "\"").c_str()); }

// ---- moving a player ----

constexpr std::uint32_t carried_magic = 0x34433454;  // "T4C4"

// Everything the next server needs of this one.
struct carried {
    std::int32_t outgoing_sequence, incoming_sequence, dropped, qport, server_id, guid;
    std::uint8_t remote[24];
    std::uint8_t connection[cl::entity - cl::userinfo];
    std::uint8_t identity[client_size - cl::identity];
};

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
    field<std::uint32_t>(c, cl::entity) = at<std::uint32_t>(0x23C3968) + slot * at<std::uint32_t>(0x23C396C);
    field<int>(c, cl::guid) = p.guid;
    field<int>(c, cl::server_id) = p.server_id;

    if (rescue)
        for (const auto offset : {cl::reliable_sequence, cl::reliable_acknowledge, cl::reliable_sent}) field<int>(c, offset) = last_command;

    const int script_id = alloc_script_id();
    field<int>(c, cl::script_id) = script_id;
    const auto variable = 0xF88D71C + script_id * 28;
    at<std::uint32_t>(variable + 0x10) = 0x74;
    at<std::uint16_t>(variable + 0x8) = 0;
    at<std::uint16_t>(variable + 0xC) = 0;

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

    const char* refusal = client_connect(slot, script_id);
    if (refusal) std::memset(c, 0, client_size);
    return refusal;
}

// ---- hooks ----

inline void (*message_target)(void* message, std::uint8_t* c);

// Called in place of the engine function: message in eax, client on the stack.
extern "C" __attribute__((naked, used)) inline void message_hook() {
    asm volatile("pushl 4(%%esp)\n\tpushl %%eax\n\tcall *%0\n\taddl $8, %%esp\n\tret" : : "m"(message_target));
}

inline bool hook_messages(void (*target)(void*, std::uint8_t*)) {
    message_target = target;
    return redirect_call(execute_message_call, execute_message, reinterpret_cast<const void*>(&message_hook));
}

using address_function = const char*(__cdecl*)(netadr);
inline bool hook_status_addresses(address_function target) {
    bool all = true;
    for (const auto call : status_address_calls) all &= redirect_call(call, 0x56E5A0, reinterpret_cast<const void*>(target));
    return all;
}

// The entity starts with its number, which for players is the slot.
inline void (__cdecl* say_listener)(const char* text, const std::int32_t* entity, int to_team);
constexpr std::uint32_t say_address = say;
inline const std::uint32_t say_target = say_address;

// Called in place of the engine function, and goes on to it with everything as it was.
extern "C" __attribute__((naked, used)) inline void say_hook() {
    asm volatile("pushl %%eax\n\tpushl 12(%%esp)\n\tpushl 12(%%esp)\n\tpushl 8(%%esp)\n\tcall *%0\n\taddl $12, %%esp\n\tpopl %%eax\n\tjmp *%1"
                 : : "m"(say_listener), "m"(say_target));
}

inline bool hook_chat(void(__cdecl* listener)(const char*, const std::int32_t*, int)) {
    say_listener = listener;
    bool all = true;
    for (const auto call : say_calls) all &= redirect_call(call, say, reinterpret_cast<const void*>(&say_hook));
    return all;
}

}  // namespace engine
