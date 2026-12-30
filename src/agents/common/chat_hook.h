// Keeping what a muted player says from everybody. Every game writes chat to its log first and then gives it to one player after
// the other. That is left out while withholds_chat is set, so the log still has it.
#pragma once
#include "patch.h"
#include <atomic>

namespace engine {

inline std::uint32_t withholds_chat;  // for the line the game is about to pass on
inline std::atomic<bool> can_withhold_chat;

#if defined(_WIN32) && !defined(_WIN64)
// What the function is given stays as it is, since each game has its own way for that. The caller tidies up in all of them.
inline void* give_chat_before;
extern "C" __attribute__((naked, used)) inline void give_chat_hook() {
    asm volatile("cmpl $0, %0\n\tjne 1f\n\tjmp *%1\n1:\tret" : : "m"(withholds_chat), "m"(give_chat_before));
}
// By how it starts, see replace_function.
template <std::size_t size> bool hook_giving_chat(std::uintptr_t function, const std::uint8_t (&first)[size]) {
    give_chat_before = replace_function(function, reinterpret_cast<const void*>(&give_chat_hook), first, size);
    return can_withhold_chat = give_chat_before != nullptr;
}
#else
// The call that does it. More arguments than any of them has, all of the size of a register.
template <int which> std::uintptr_t give_chat;
template <int which> void give_chat_hook(std::uintptr_t a, std::uintptr_t b, std::uintptr_t c, std::uintptr_t d, std::uintptr_t e, std::uintptr_t f, std::uintptr_t g) {
    if (!withholds_chat) reinterpret_cast<void (*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uintptr_t)>(give_chat<which>)(a, b, c, d, e, f, g);
}
template <int which = 0> bool hook_giving_chat(std::uintptr_t call) {
    give_chat<which> = call + 5 + memory<std::int32_t>(call + 1);
    return can_withhold_chat = redirect_call(call, give_chat<which>, reinterpret_cast<const void*>(&give_chat_hook<which>));
}
#endif

}  // namespace engine
