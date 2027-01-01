// World at War zombies and co-op (t4sp.exe, sha256 f26d4552...) addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file and t4mp/family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "World at War zombies";

constexpr std::uint32_t client_size = 0x58D30;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x14;
constexpr std::uint32_t userinfo = 0x6F0;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x110F0, reliable_acknowledge = 0x110F4, reliable_sent = 0x110F8, message_acknowledge = 0x110FC, gamestate_message = 0x11100;
constexpr std::uint32_t entity = 0x11544;  // end of that block
constexpr std::uint32_t name = 0x11548;
constexpr std::uint32_t last_packet_time = 0x11614, last_connect_time = 0x11618, next_snapshot_time = 0x1161C, ping = 0x323E4;
constexpr std::uint32_t unsent_buffer = 0x323F4, fragment_buffer = 0x523F4;
constexpr std::uint32_t guid = 0x52BF4, script_id = 0x52BF8, is_bot = 0x52BFC, server_id = 0x52C00;
constexpr std::uint32_t voice_flag = 0x554D4;
// Stats, which parts of them have arrived, then identity strings and ids, to end of struct.
// Unlike multiplayer it drops a player without stats rather than asking for them.
constexpr std::uint32_t identity = 0x554D5, command_bytes = 0x208, texts[] = {0x574D6, 0x574F7};
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t size = 0x2348, session_state = 0x20AC, score = 0x20BC; }

namespace script_variable { using id = std::uint16_t; constexpr std::uint32_t first = 0x3914710, size = 16, type = 0x8, links[] = {0x4, 0x6}; }

namespace address {
constexpr std::uint32_t clients = 0x2547090, game_clients = 0x18F5D88, entities = 0x23D4AD8, entity_size = 0x23D4ADC;
constexpr std::uint32_t sv_maxclients = 0x23D5C30, sv_running = 0x1F552DC, g_gametype = 0x23D5C70, time = 0x2547084, server_id = 0x46E5124;
constexpr std::uint32_t command_nesting = 0x1F52938, command_argc = 0x1F5297C, command_argv = 0x1F5299C;
constexpr std::uint32_t find_dvar = 0x5EDE30, address_text = 0x677C30;
constexpr std::uint32_t drop_client = 0x62F250, userinfo_changed = 0x630650, send_command = 0x633FA0, send_map_state = 0x62F500;
constexpr std::uint32_t alloc_script_id = 0x68FCE0, script_strings = 0x3702390, script_get_string = 0x699F30, script_add_string = 0x69A7E0, script_add_int = 0x69A610;
constexpr std::uint32_t client_connect_call = 0x62EF47, change_map_text = 0x8877A8;
// NET_AdrToString is called for each player by the status command.
constexpr std::uint32_t status_address_calls[] = {0x62C8F8};
// SV_ExecuteClientMessage and the only place it is called from, which is a jump.
constexpr std::uint32_t execute_message = 0x630F70, execute_message_call = 0x6357AA;
// G_Say and its call for "say". There is no team chat.
constexpr std::uint32_t say = 0x4F4CD0, say_calls[] = {0x4F4EBA};
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x4F4B90;
constexpr std::uint8_t give_chat_start[] = {0x81, 0xEC, 0xC8, 0, 0, 0};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x63099D;
constexpr std::uint32_t log_print = 0x67D3D0, level_time = 0x18F6DC8;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0, 0x08, 0, 0};
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x59AE7F, goodbye_call = 0x6339F2;
}  // namespace address

}  // namespace engine

#include "../t4mp/family.h"

namespace engine {

constexpr std::uint32_t carried_magic = 0x315A3454;  // "T4Z1"

// Message in eax, client in ecx.
inline void execute_client_message(void* message, std::uint8_t* c) {
    std::uint32_t eax = reinterpret_cast<std::uint32_t>(message), ecx = reinterpret_cast<std::uint32_t>(c), edx = address::execute_message;
    asm volatile("call *%%edx" : "+a"(eax), "+c"(ecx), "+d"(edx) : : "ebx", "esi", "edi", T4_CLOBBERS);
}
inline bool log_has_real_time() { return false; }  // not in this one

extern "C" __attribute__((naked, used)) inline void message_hook() {
    asm volatile("pushl %%ecx\n\tpushl %%eax\n\tcall *%0\n\taddl $8, %%esp\n\tret" : : "m"(message_target));
}

// Text in eax, the entity on the stack.
extern "C" __attribute__((naked, used)) inline void say_hook() {
    asm volatile("pushl %%eax\n\tpushl $0\n\tpushl 12(%%esp)\n\tpushl 8(%%esp)\n\tcall *%0\n\taddl $12, %%esp\n\tpopl %%eax\n\tjmp *%1"
                 : : "m"(say_listener), "m"(say_target));
}

}  // namespace engine
