// Clients take the server's mod from the settings that come with a map. The games up to Call of Duty 2 leave out those that are
// empty, so nobody is told that a server has no mod, and whoever comes from one that has keeps it. Call of Duty 4 says so itself.
#pragma once
#include <cstring>

namespace engine {

// The settings with a mod named, if only as none. A client that has none does nothing about that.
inline const char* with_mod_named(const char* settings) {
    constexpr char none[] = "\\fs_game\\";
    static char text[0x2000];  // the most that the games copy
    const auto length = std::strlen(settings);
    if (std::strstr(settings, none) || length + sizeof none > sizeof text) return settings;
    std::memcpy(text, settings, length);
    std::memcpy(text + length, none, sizeof none);
    return text;
}

}  // namespace engine
