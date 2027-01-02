// Call of Duty: United Offensive 1.51 for Linux (coduo_lnxded, sha256 24b0d826...) addresses and layouts. See common/engine-interface.md for what the
// shared code expects of this file and of ../cod1/family.h.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "United Offensive";
constexpr std::uint32_t message_size = 0x8000, client_size = 0xAB0B4;

// client_t offsets. The same in both games up to the frames.
namespace cl {
constexpr std::uint32_t state = 0x0;
constexpr std::uint32_t userinfo = 0xC;  // start of the block that moves with the player
constexpr std::uint32_t reliable_sequence = 0x1060C, reliable_acknowledge = 0x10610, reliable_sent = 0x10614, message_acknowledge = 0x10618, gamestate_message = 0x1061C;
constexpr std::uint32_t entity = 0x10A40;  // end of that block
constexpr std::uint32_t name = 0x10A44;
constexpr std::uint32_t last_packet_time = 0x10C1C, last_connect_time = 0x10C20, next_snapshot_time = 0x10C24;
constexpr std::uint32_t ping = 0x9B030, netchan = 0x9B040, guid = 0xAB080, script_id = 0xAB084, is_bot = 0xAB088, server_id = 0xAB08C, punkbuster_id = 0xAB090;
}  // namespace cl

// gclient_t offsets
namespace gc { constexpr std::uint32_t session_state = 0x4504, score = 0x4514; }

constexpr std::uint32_t log_time_offset = 0x1EC;  // in the game's "level"

namespace address {
constexpr std::uint32_t clients = 0x84F7010, time = 0x84F7008, server_id = 0x80F5100, server_state = 0x8494A80, sv_maxclients = 0x8494A64, sv_running = 0x84897C0;
constexpr std::uint32_t game = 0x80F5104, game_clients = 0x84F6EA8, game_client_size = 0x84F6EAC;
constexpr std::uint32_t drop_client = 0x808BA15, free_script_id = 0x8094DE7, userinfo_changed = 0x808D2C7, send_map_state = 0x808BC48, send_command = 0x8092F86;
constexpr std::uint32_t entity_of = 0x808E0E8, set_up_channel = 0x8083F57, new_script_id = 0x80A6AAC, call_game = 0x809BFB4;
constexpr std::uint32_t command_argc = 0x805FF1E, command_argv = 0x805FF28, execute = 0x80603E9, begin_redirect = 0x806FDE8, end_redirect = 0x806FE21, printed = 0x8070248;
constexpr std::uint32_t variable_text = 0x8073B14, address_text = 0x80848F8, change_map_text = 0x80E571F;
constexpr std::uint32_t is_lan_address = 0x80CA1BC, authorize = 0x8089C3F, challenges = 0x84F7060, challenge_size = 0x54;
// Where functions are called from, to be called instead of them.
constexpr std::uint32_t frame_call = 0x8071F9E, frame = 0x8095202, execute_message_call = 0x8094C47, execute_message = 0x808DBA1;
constexpr std::uint32_t typed_call = 0x808D622, load_call = 0x809BE20, load = 0x80C9071, status_address_call = 0x80890B4;
constexpr std::uint32_t script_function_call = 0x809E8ED, script_method_call = 0x809EB29;
constexpr std::uint32_t settings_text = 0x80748C0, settings_calls[] = {0x8092119, 0x80955CD};
constexpr std::uint32_t lan_calls[] = {0x8089950, 0x808DCEB}, authorize_calls[] = {0x8089C33, 0x808DD39};
// What starts a login, and what asks to be let in. The game itself also calls the second, once it knows who someone is.
constexpr std::uint32_t challenge_call = 0x80945B2, connect_call = 0x809466C, print_out_of_band = 0x8084D76;
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x807068C, goodbye_call = 0x8092909;
}  // namespace address

// In the game library: see ../cod1/engine.h.
constexpr std::uint32_t load_scripts = 0x66628, end_load_call = 0x66673, start_mode_call = 0x58B52;

constexpr std::uint32_t carried_magic = 0x4F554F43;  // "COUO";

}  // namespace engine

#include "../cod1/family.h"
