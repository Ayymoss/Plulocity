// Black Ops zombies (t5sp.exe, as shipped with Plutonium r5417) addresses and layouts.
// See common/engine-interface.md for what the shared code expects of this file and t5mp/family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "Black Ops zombies";

enum client_state { cs_free, cs_zombie, cs_connected, cs_loading, cs_active };

constexpr std::uint32_t client_size = 0x406C0;

// client_t offsets
namespace cl {
constexpr std::uint32_t state = 0x0, netchan = 0x14;
constexpr std::uint32_t userinfo = 0x71C;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x10F1C, reliable_acknowledge = 0x10F20, reliable_sent = 0x10F24, message_acknowledge = 0x10F28, gamestate_message = 0x10F30;
constexpr std::uint32_t entity = 0x11370;  // end of that block
constexpr std::uint32_t name = 0x11374;
constexpr std::uint32_t logged_id = 0x113A0;  // who the game log and scripts say they are
constexpr std::uint32_t last_packet_time = 0x11450, last_connect_time = 0x11454, next_snapshot_time = 0x11458, last_snapshot = 0x1145C;
constexpr std::uint32_t ping = 0x2B8E4, unsent_buffer = 0x2B8F4, fragment_buffer = 0x3B8F4;
using script_id_type = std::uint16_t;
constexpr std::uint32_t guid = 0x3C0F4, script_id = 0x3C0F8, is_bot = 0x3C0FC, server_id = 0x3C100;
constexpr std::uint32_t voice_flag = 0x3E9D4;
// With which parts have arrived, then the player's identity. It drops a player without stats.
constexpr std::uint32_t stats = 0x3E9D5, stats_end = 0x406C0, told_until = 0x3EE58, texts[] = {0x3EE6C, 0x3EE8D};
constexpr int command_bytes = 0x208;
constexpr std::uint32_t none_yet[] = {last_snapshot, 0x10F2C};
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t size = 0x1D28, session_state = 0x1A14, score = 0x1B88; }

namespace address {
constexpr std::uint32_t clients = 0x286D01C, game_clients = 0x1C03140, entities = 0x2865E58, entity_size = 0x2865E5C;
constexpr std::uint32_t com_maxclients = 0x2481720, sv_running = 0x243FD3C, mapname = 0x2899CEC, g_gametype = 0x2866FFC, time = 0x286D014, server_id = 0x27F760C;
constexpr std::uint32_t command_nesting = 0x243D208, command_argc = 0x243D28C, command_argv = 0x243D2AC;
constexpr std::uint32_t find_dvar = 0x5AE810, address_text = 0x40D790, netchan_setup = 0x52BDD0;
constexpr std::uint32_t drop_client = 0x51F980, userinfo_changed = 0x62E1D0, send_command = 0x6106E0, send_map_state = 0x506320;
constexpr std::uint32_t alloc_script_id = 0x438800, script_get_string = 0x567CB0, script_add_string = 0x5FD1F0, script_add_int = 0x45DBB0;
constexpr std::uint32_t client_connect_call = 0x4597CF, change_map_text = 0xA0A344, connected_text = 0x9BE8B8;
constexpr std::uint32_t execute_message_call = 0x5C03E1, status_address_call = 0x87CE02;
// G_Say and its call for "say". There is no team chat.
constexpr std::uint32_t say = 0x49A790, say_calls[] = {0x4AF7FB};
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x7DB3D0;
constexpr std::uint8_t give_chat_start[] = {0x81, 0xEC, 0xC0, 0, 0, 0};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x4FB3BD;
constexpr std::uint32_t log_print = 0x69EA30, level_time = 0x1C04890;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0, 0x08, 0, 0};
constexpr std::uint32_t session_id = 0x1112A9C;
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x5DF323, goodbye_call = 0x5142DD;
}  // namespace address

constexpr int login_base = 10;  // of the number that says who logs in
constexpr std::uint32_t carried_magic = 0x325A3554;  // "T5Z2"

}  // namespace engine

#include "../t5mp/family.h"

namespace engine {

inline void prepare_slot(int) {}
// Commands are kept in place here.
inline void to_carry(std::uint8_t*, const std::uint8_t*) {}
inline void arrived(std::uint8_t*) {}
inline bool are_commands_right(std::uint8_t*) { return true; }

inline bool log_has_real_time() { return false; }  // not in this one

}  // namespace engine
