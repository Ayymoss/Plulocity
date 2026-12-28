// Call of Duty 2 with CoD2x. Only for players who have that too, so nobody is moved between these and the others.
#pragma once
#include <cstdint>

namespace engine {
constexpr const char* game_name = "CoD2x";
constexpr std::uint32_t carried_magic = 0x58324F43;  // "CO2X"
}  // namespace engine

#include "../cod2/family.h"
