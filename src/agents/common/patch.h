// Reading the game's memory, and changing which function a call in it goes to.
#pragma once
#include <windows.h>

#include <cstdint>

template <typename T> T& memory(std::uint32_t address) { return *reinterpret_cast<T*>(address); }

// Points an existing call or jump instruction somewhere else, if it is the one expected.
inline bool redirect_call(std::uint32_t call, std::uint32_t expected, const void* replacement) {
    const auto operand = call + 1;
    const auto instruction = memory<std::uint8_t>(call);
    if ((instruction != 0xE8 && instruction != 0xE9) || memory<std::uint32_t>(operand) != expected - (operand + 4)) return false;
    DWORD old;
    if (!VirtualProtect(reinterpret_cast<void*>(operand), 4, PAGE_EXECUTE_READWRITE, &old)) return false;
    memory<std::uint32_t>(operand) = reinterpret_cast<std::uint32_t>(replacement) - (operand + 4);
    VirtualProtect(reinterpret_cast<void*>(operand), 4, old, &old);
    FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<void*>(operand), 4);
    return true;
}

