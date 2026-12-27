// Stepping into G_LogPrintf(format, ...), which every game has. Everything the game and its scripts log goes through it,
// also if there is no file.
#pragma once
#include <cstdarg>
#include <cstdint>
#include <cstdio>

#include "patch.h"

namespace engine {

inline void (*log_listener)(const char* text);
inline void (*log_before)(const char* format, ...);

inline void log_hook(const char* format, ...) {
    char text[0x400];  // the engines' own limit
    va_list arguments;
    va_start(arguments, format);
    std::vsnprintf(text, sizeof text, format, arguments);
    va_end(arguments);
    log_listener(text);
    log_before("%s", text);
}

#ifndef _WIN64
// By how it starts, see replace_function.
template <std::size_t size> bool hook_log_function(std::uintptr_t function, const std::uint8_t (&first)[size], void (*listener)(const char*)) {
    log_listener = listener;
    log_before = reinterpret_cast<decltype(log_before)>(replace_function(function, reinterpret_cast<const void*>(&log_hook), first, size));
    return log_before;
}
#endif

// Where someone else has put a jump to their own already, who is called after us.
inline bool hook_log_jump(std::uintptr_t function, void (*listener)(const char*)) {
    if (memory<std::uint8_t>(function) != 0xE9) return false;
    const auto theirs = function + 5 + memory<std::int32_t>(function + 1);
    log_listener = listener;
    log_before = reinterpret_cast<decltype(log_before)>(theirs);
    return redirect_call(function, theirs, reinterpret_cast<const void*>(&log_hook));
}

}  // namespace engine
