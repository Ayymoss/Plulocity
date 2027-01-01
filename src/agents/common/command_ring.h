// For games that keep the texts of a player's server commands in one room, one after the other, with pointers to them. A copy of
// the player has places in that room instead: 1 is its start, and 0 is no text.
#pragma once
#include <cstdint>
#include <cstring>

namespace engine {

constexpr std::uint32_t command_room = 0x4000;

// text and commands: where the texts and the pointers are. Pointer: as wide as the game's. Each has a time and a type after it.
template <typename Pointer> struct command_ring {
    static constexpr std::uint32_t apart = sizeof(Pointer) + 8;

    static Pointer& at(std::uint8_t* commands, int n) { return *reinterpret_cast<Pointer*>(commands + n * apart); }

    static void to_places(std::uint8_t* commands, const std::uint8_t* text) {
        for (int i = 0; i < 128; ++i) {
            const Pointer place = at(commands, i) - reinterpret_cast<Pointer>(text);
            at(commands, i) = at(commands, i) && place < command_room ? place + 1 : 0;
        }
    }
    // Somebody rescued has more commands behind them than their copy has texts. The game reads whichever the player says they have
    // not got, and crashes on none at all. So those are empty. This one is in no room, so it is no text again in a copy of them.
    static void to_pointers(std::uint8_t* commands, const std::uint8_t* text) {
        static const char empty[4] = {};
        for (int i = 0; i < 128; ++i) {
            auto& p = at(commands, i);
            p = p ? p + reinterpret_cast<Pointer>(text) - 1 : reinterpret_cast<Pointer>(empty);
        }
    }
    // Whether each is one, and there is a text for all that the player has yet to confirm.
    static bool are_places(std::uint8_t* commands, std::int32_t said, std::int32_t confirmed) {
        for (int i = 0; i < 128; ++i) if (at(commands, i) > command_room) return false;
        for (int i = confirmed + 1; i <= said; ++i) if (!at(commands, i & 127)) return false;
        return true;
    }
};

}  // namespace engine
