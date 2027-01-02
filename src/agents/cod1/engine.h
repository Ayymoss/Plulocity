// Call of Duty 1.5 for Linux (cod_lnxded, sha256 3263112b...) addresses and layouts. See common/engine-interface.md for what the
// shared code expects of this file and of family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "Call of Duty";
constexpr std::uint32_t message_size = 0x4000, client_size = 0x5A9B4;

// client_t offsets. The same in both games up to the frames.
namespace cl {
constexpr std::uint32_t state = 0x0;
constexpr std::uint32_t userinfo = 0xC;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x1060C, reliable_acknowledge = 0x10610, reliable_sent = 0x10614, message_acknowledge = 0x10618, gamestate_message = 0x1061C;
constexpr std::uint32_t entity = 0x10A40;  // end of that block
constexpr std::uint32_t name = 0x10A44;
constexpr std::uint32_t last_packet_time = 0x10C1C, last_connect_time = 0x10C20, next_snapshot_time = 0x10C24;
constexpr std::uint32_t ping = 0x52930, netchan = 0x52940, guid = 0x5A980, script_id = 0x5A984, is_bot = 0x5A988, server_id = 0x5A98C, punkbuster_id = 0x5A990;
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t session_state = 0x20CC, score = 0x20DC; }

constexpr std::uint32_t log_time_offset = 0x1E8;  // in the game's "level"

namespace address {
constexpr std::uint32_t clients = 0x83CCD90, time = 0x83CCD88, server_id = 0x80EE800, server_state = 0x836B820, sv_maxclients = 0x836B804, sv_running = 0x8360560;
constexpr std::uint32_t game = 0x80EE804, game_clients = 0x83CCC48, game_client_size = 0x83CCC4C;
constexpr std::uint32_t drop_client = 0x808AC11, free_script_id = 0x8093E86, userinfo_changed = 0x808C4FD, send_map_state = 0x808AE44, send_command = 0x80920DE;
constexpr std::uint32_t entity_of = 0x808D314, set_up_channel = 0x808346F, new_script_id = 0x80A5AB4, call_game = 0x809AFBC;
constexpr std::uint32_t command_argc = 0x80600EA, command_argv = 0x80600F4, execute = 0x80605B5, begin_redirect = 0x806F7B0, end_redirect = 0x806F7E9, printed = 0x806FC10;
constexpr std::uint32_t variable_text = 0x807347C, address_text = 0x8083E10, change_map_text = 0x80DF81F;
constexpr std::uint32_t is_lan_address = 0x80D4EBC, authorize = 0x8088E3B, challenges = 0x83CCDE0, challenge_size = 0x54;
// Where functions are called from, to be called instead of them. The add-on that most servers have leaves these alone,
// except for the two that look for a script's functions.
constexpr std::uint32_t frame_call = 0x8071920, frame = 0x80942A1, execute_message_call = 0x8093CE6, execute_message = 0x808CDD0;
constexpr std::uint32_t typed_call = 0x808C851, load_call = 0x809AE28, load = 0x80D3CDD, status_address_call = 0x80882B3;
constexpr std::uint32_t script_function_call = 0x809D8F5, script_method_call = 0x809DB31;
constexpr std::uint32_t settings_text = 0x8074228, settings_calls[] = {0x80912BB, 0x8094665};  // of a kind, when a map starts and when one has changed
constexpr std::uint32_t lan_calls[] = {0x8088B4C, 0x808CF1A}, authorize_calls[] = {0x8088E2F, 0x808CF68};
// What starts a login, and what asks to be let in. The game itself also calls the second, once it knows who someone is.
constexpr std::uint32_t challenge_call = 0x8093651, connect_call = 0x809370B, print_out_of_band = 0x808428E;
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x8070054, goodbye_call = 0x8091A60;
}  // namespace address

// In the game library: GScr_LoadScripts, and from there the calls of Scr_EndLoadScripts in it and of Scr_StartupGameType.
constexpr std::uint32_t load_scripts = 0x5B7ED, end_load_call = 0x5B820, start_mode_call = 0x4F54C;

constexpr std::uint32_t carried_magic = 0x31444F43;  // "COD1";

}  // namespace engine

#include "family.h"
