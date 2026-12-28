// Call of Duty 2 with zk_libcod, or nothing added. Its players may have the game as it is sold, or CoD2x.
#pragma once
#include <cstdint>

namespace engine {
constexpr const char* game_name = "Call of Duty 2";
constexpr std::uint32_t carried_magic = 0x31324F43;  // "CO21"
}  // namespace engine

#include "family.h"
