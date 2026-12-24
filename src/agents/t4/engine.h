// World at War multiplayer (t4mp.exe, sha256 943bb930...) addresses and layouts.
#pragma once
#include <cstdint>
#include <cstring>

namespace t4 {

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

template <typename T> T& at(std::uint32_t address) { return *reinterpret_cast<T*>(address); }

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

}  // namespace t4
