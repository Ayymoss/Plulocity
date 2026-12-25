// Reading the game's memory, and changing which function a call in it goes to.
#pragma once
#include <cstdint>
#include <cstring>

#include "platform.h"

template <typename T> T& memory(std::uint32_t address) { return *reinterpret_cast<T*>(address); }

inline bool write_code(std::uint32_t address, const void* bytes, std::size_t size) {
    auto* const to = reinterpret_cast<void*>(address);
#ifdef _WIN32
    DWORD old;
    if (!VirtualProtect(to, size, PAGE_EXECUTE_READWRITE, &old)) return false;
    std::memcpy(to, bytes, size);
    VirtualProtect(to, size, old, &old);
    FlushInstructionCache(GetCurrentProcess(), to, size);
#else
    const std::uint32_t page = static_cast<std::uint32_t>(sysconf(_SC_PAGESIZE)), first = address & ~(page - 1), length = address + size - first;
    if (mprotect(reinterpret_cast<void*>(first), length, PROT_READ | PROT_WRITE | PROT_EXEC)) return false;
    std::memcpy(to, bytes, size);
    mprotect(reinterpret_cast<void*>(first), length, PROT_READ | PROT_EXEC);
#endif
    return true;
}

// Points an existing call or jump instruction somewhere else, if it is the one expected.
inline bool redirect_call(std::uint32_t call, std::uint32_t expected, const void* replacement) {
    const auto operand = call + 1;
    const auto instruction = memory<std::uint8_t>(call);
    if ((instruction != 0xE8 && instruction != 0xE9) || memory<std::uint32_t>(operand) != expected - (operand + 4)) return false;
    const auto distance = reinterpret_cast<std::uint32_t>(replacement) - (operand + 4);
    return write_code(operand, &distance, sizeof distance);
}
