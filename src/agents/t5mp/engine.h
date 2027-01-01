// Black Ops multiplayer (t5mp.exe, as shipped with Plutonium r5417) addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file and family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "Black Ops multiplayer";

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
using script_id_type = std::uint32_t;
constexpr std::uint32_t guid = 0x5A544, script_id = 0x5A548, is_bot = 0x5A550, server_id = 0x5A558;
constexpr std::uint32_t voice_flag = 0x5CE48;
constexpr std::uint32_t stats = 0x5CE49;  // with which parts have arrived, then the player's identity
constexpr std::uint32_t stats_end = 0x7C2E0, told_until = 0x7C26C, texts[] = {0x7C284, 0x7C2A5};
constexpr int command_bytes = 0;  // of any length
constexpr std::uint32_t none_yet[] = {last_snapshot};
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t size = 0x2A28, session_state = 0x26E8, score = 0x2864; }

namespace address {
constexpr std::uint32_t clients = 0x372D11C, game_clients = 0x3443800, entities = 0x37195A8, entity_size = 0x37195AC;
constexpr std::uint32_t com_maxclients = 0x35A0360, sv_running = 0x355E970, mapname = 0x37499CC, g_gametype = 0x37499C0, time = 0x372D10C, server_id = 0x36BD368;
constexpr std::uint32_t command_nesting = 0x355BD88, command_argc = 0x355BE0C, command_argv = 0x355BE2C;
constexpr std::uint32_t find_dvar = 0x512F70, address_text = 0x49F970, netchan_setup = 0x547150;
constexpr std::uint32_t drop_client = 0x5A0DC0, userinfo_changed = 0x65A150, send_command = 0x588B10, send_map_state = 0x4A1940;
constexpr std::uint32_t alloc_script_id = 0x5B8400, script_get_string = 0x6A8160, script_add_string = 0x68B8C0, script_add_int = 0x49F830;
constexpr std::uint32_t client_connect_call = 0x48B630, change_map_text = 0xA464B0, connected_text = 0xA321EC;
constexpr std::uint32_t execute_message_call = 0x55B2A8, status_address_call = 0x876242;
// G_Say and its calls for "say" and "say_team".
constexpr std::uint32_t say = 0x51BBD0, say_calls[] = {0x63DBE2, 0x63DC2A};
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x82F0F0;
constexpr std::uint8_t give_chat_start[] = {0x81, 0xEC, 0xC0, 0, 0, 0};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x58DA1C;
constexpr std::uint32_t log_print = 0x5CD250, level_time = 0x3443F4C, log_in_seconds = 0x33A3688;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0, 0x08, 0, 0};
constexpr std::uint32_t session_id = 0x295C9A4;
// Where the server's part of the engine takes packets in, and where all of it sends them.
constexpr std::uint32_t receive_packet = 0x694B30, receive_calls[] = {0x586918, 0x58696B}, send_packet = 0x4128A0, send_call = 0x41B806;
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x650CF3, goodbye_call = 0x4B85F5;
}  // namespace address

constexpr int login_base = 16;  // of the number that says who logs in
constexpr std::uint32_t carried_magic = 0x32433554;  // "T5C2"

}  // namespace engine

#include "family.h"

namespace engine {

inline void prepare_slot(int slot) {
    field<std::int8_t>(client(slot), cl::local_login) = -1;  // none
    call<void>(0x50F800, slot);
}

using ring = command_ring<std::uint32_t>;
inline void to_carry(std::uint8_t* connection, const std::uint8_t* c) { ring::to_places(connection + (cl::commands - cl::userinfo), c + cl::command_text); }
inline void arrived(std::uint8_t* c) { ring::to_pointers(c + cl::commands, c + cl::command_text); }
inline bool are_commands_right(std::uint8_t* connection) {
    connection[cl::command_text - 1 - cl::userinfo] = connection[cl::command_text + command_room - 1 - cl::userinfo] = 0;
    const auto next = *reinterpret_cast<const std::uint32_t*>(connection + (cl::command_text + command_room - cl::userinfo));  // where the next one goes
    const auto number = [connection](std::uint32_t at) { return *reinterpret_cast<const std::int32_t*>(connection + (at - cl::userinfo)); };
    return next <= command_room && ring::are_places(connection + (cl::commands - cl::userinfo), number(cl::reliable_sequence), number(cl::reliable_acknowledge));
}

// g_logTimeStampInSeconds
inline bool log_has_real_time() { return at<dvar*>(address::log_in_seconds) && at<dvar*>(address::log_in_seconds)->current.enabled; }

}  // namespace engine

