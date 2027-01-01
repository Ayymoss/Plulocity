// World at War multiplayer (t4mp.exe, sha256 943bb930...) addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file and family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "World at War multiplayer";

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
constexpr std::uint32_t command_bytes = 0x408, texts[] = {0xBA05A, 0xBA07B};
constexpr std::uint32_t identity = 0xBA05A;  // identity strings and ids, to end of struct. Stats before it are asked for again
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t size = 0x3C68, session_state = 0x39AC, score = 0x39C0; }

namespace script_variable { using id = std::uint32_t; constexpr std::uint32_t first = 0xF88D71C, size = 28, type = 0x10, links[] = {0x8, 0xC}; }

namespace address {
constexpr std::uint32_t clients = 0x28C7B10, game_clients = 0x21F1178, entities = 0x23C3968, entity_size = 0x23C396C;
constexpr std::uint32_t sv_maxclients = 0x23C3AA8, sv_running = 0x2269350, g_gametype = 0x23C3AD8, time = 0x28C7B04, server_id = 0x113683A0;
constexpr std::uint32_t command_nesting = 0x22469B0, command_argc = 0x22469F4, command_argv = 0x2246A14;
constexpr std::uint32_t find_dvar = 0x5C4170, address_text = 0x56E5A0;
constexpr std::uint32_t drop_client = 0x576FD0, userinfo_changed = 0x5786D0, send_command = 0x57D690, send_map_state = 0x577210;
constexpr std::uint32_t alloc_script_id = 0x64B470, script_strings = 0xF66B3B8, script_get_string = 0x656350, script_add_string = 0x656BD0, script_add_int = 0x656A10;
constexpr std::uint32_t client_connect_call = 0x576CB2, change_map_text = 0x873D9C;
// NET_AdrToString is called for each player by the status and teamstatus commands.
constexpr std::uint32_t status_address_calls[] = {0x574478, 0x5747BE};
// SV_ExecuteClientMessage and the only place it is called from.
constexpr std::uint32_t execute_message = 0x579170, execute_message_call = 0x57ECD8;
// G_Say and its calls for "say" and "say_team".
constexpr std::uint32_t say = 0x4F0310, say_calls[] = {0x4F15B0, 0x4F0514};
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x4F0140;
constexpr std::uint8_t give_chat_start[] = {0x81, 0xEC, 0xC4, 0, 0, 0};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x578A6A;
constexpr std::uint32_t log_print = 0x4FFAB0, level_time = 0x21F13B4, log_in_seconds = 0x205A310;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0x08, 0x08, 0, 0};
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x563013, goodbye_call = 0x57D1D0;
}  // namespace address

}  // namespace engine

#include "family.h"

namespace engine {

constexpr std::uint32_t carried_magic = 0x34433454;  // "T4C4"

// Message in eax, client on the stack.
inline void execute_client_message(void* message, std::uint8_t* c) {
    call_eax_stack(address::execute_message, reinterpret_cast<std::uint32_t>(message), reinterpret_cast<std::uint32_t>(c));
}
// g_logTimeStampInSeconds
inline bool log_has_real_time() { return at<dvar*>(address::log_in_seconds) && at<dvar*>(address::log_in_seconds)->current.enabled; }

extern "C" __attribute__((naked, used)) inline void message_hook() {
    asm volatile("pushl 4(%%esp)\n\tpushl %%eax\n\tcall *%0\n\taddl $8, %%esp\n\tret" : : "m"(message_target));
}

// Text in eax; the entity and 0, or 1 for team chat, on the stack.
extern "C" __attribute__((naked, used)) inline void say_hook() {
    asm volatile("pushl %%eax\n\tpushl 12(%%esp)\n\tpushl 12(%%esp)\n\tpushl 8(%%esp)\n\tcall *%0\n\taddl $12, %%esp\n\tpopl %%eax\n\tjmp *%1"
                 : : "m"(say_listener), "m"(say_target));
}

}  // namespace engine
