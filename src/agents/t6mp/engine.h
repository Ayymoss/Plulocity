// Black Ops II multiplayer (t6mp.exe, as shipped with Plutonium r5417): where things are.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "Black Ops II multiplayer";

namespace where {
constexpr std::uint32_t
    clients = 0x291C0C0,
    time = 0x291C0B0,
    server_id = 0x28E5F48,
    game_clients = 0x2366B80,
    command_nesting = 0x255DD48,
    command_argc = 0x255DDCC,
    command_argv = 0x255DDEC,
    is_running = 0x2562BC8,
    slots = 0x25E456C,
    entities = 0x28EFD98,
    entity_size = 0x28EFD9C,
    expected = 0x29287B0,
    dvar_integer = 0x44DFC0,
    dvar_enabled = 0x6226F0,
    dvar_find = 0x563A70,
    dvar_text = 0x6EAC80,
    script_string = 0x67C6A0,
    script_add_string = 0x4F1650,
    script_add_integer = 0x57AFF0,
    drop = 0x658610,
    userinfo_changed = 0x401600,
    map_state = 0x694A90,
    send_command = 0x594050,
    execute_call = 0x406811,
    fresh_slot = 0x695F70,
    new_script_id = 0x5B98F0,
    netchan_setup = 0x48C0F0,
    connect_call = 0x67107F,
    migrate = 0x892FE0, migration_calls[] = {0x670BEE, 0x670DE1},
    address_text = 0x5287D0,
    say = 0x6A7A40,
    say_call = 0x47E618,
    say_team_call = 0x47E65F,
    text_new_map = 0xC47030,
    text_qport = 0xC408C0;
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x82BB50;
constexpr std::uint8_t give_chat_start[] = {0x83, 0xEC, 0x40, 0x53, 0x8B, 0x5C, 0x24, 0x48};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x45A35A;
constexpr std::uint32_t log_print = 0x5BFAC0, level_time = 0x2367318, log_in_seconds = 0x22B6808;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0, 0x08, 0, 0};
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x67AA18, goodbye_call = 0x49FD2D;
}  // namespace where

}  // namespace engine

#include "family.h"
