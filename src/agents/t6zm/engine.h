// Black Ops II zombies (t6zm.exe, as shipped with Plutonium r5417): where things are.
#pragma once
#include <cstdint>

namespace engine {

constexpr const char* game_name = "Black Ops II zombies";

namespace where {
constexpr std::uint32_t
    clients = 0x28EC9C0,
    time = 0x28EC9B0,
    server_id = 0x28B6868,
    game_clients = 0x2338780,
    command_nesting = 0x252F8C8,
    command_argc = 0x252F94C,
    command_argv = 0x252F96C,
    is_running = 0x2534748,
    slots = 0x25B60E4,
    entities = 0x28C0698,
    entity_size = 0x28C069C,
    expected = 0x28F90B0,
    dvar_integer = 0x6909F0,
    dvar_enabled = 0x6F1650,
    dvar_find = 0x673C80,
    dvar_text = 0x63C110,
    script_string = 0x488110,
    script_add_string = 0x6A7A70,
    script_add_integer = 0x643A40,
    drop = 0x656170,
    userinfo_changed = 0x4225E0,
    map_state = 0x45F270,
    send_command = 0x5F4F10,
    execute_call = 0x4CF4B1,
    fresh_slot = 0x4AF8C0,
    new_script_id = 0x622630,
    netchan_setup = 0x6A98E0,
    connect_call = 0x501F0F,
    migrate = 0x891C50, migration_calls[] = {0x501A7E, 0x501C71},
    address_text = 0x5DCD30,
    say = 0x493DF0,
    say_call = 0x449148,
    say_team_call = 0x44918F,
    rounds_played = 0x233B710,  // what setroundsplayed sets, which the scripts call at the start of each round
    text_new_map = 0xC26D08,
    text_qport = 0xBE9E2C;
// G_SayTo, which gives chat to one player, and how it starts. Plutonium has a G_Say of its own, but uses this.
constexpr std::uint32_t give_chat = 0x82A3D0;
constexpr std::uint8_t give_chat_start[] = {0x83, 0xEC, 0x40, 0x53, 0x8B, 0x5C, 0x24, 0x48};
// G_LogPrintf, how it starts (sub esp), and what it reads the time from.
constexpr std::uint32_t typed_call = 0x4B8D9A;
constexpr std::uint32_t log_print = 0x44ACE0, level_time = 0x2338F18, log_in_seconds = 0x2288408;
constexpr std::uint8_t log_print_start[] = {0x81, 0xEC, 0, 0x08, 0, 0};
// Where "quit" shuts the server down, and where that tells everyone. See common/quit.h.
constexpr std::uint32_t quit_call = 0x494C97, goodbye_call = 0x62EC2D;
}  // namespace where

}  // namespace engine

#include "../t6mp/family.h"
