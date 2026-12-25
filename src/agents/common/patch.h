// Reading the game's memory, and changing which function a call in it goes to.
#pragma once
#include <cstdint>
#include <cstring>

#include "platform.h"

template <typename T> T& memory(std::uintptr_t address) { return *reinterpret_cast<T*>(address); }

inline bool write_code(std::uintptr_t address, const void* bytes, std::size_t size) {
    auto* const to = reinterpret_cast<void*>(address);
#ifdef _WIN32
    DWORD old;
    if (!VirtualProtect(to, size, PAGE_EXECUTE_READWRITE, &old)) return false;
    std::memcpy(to, bytes, size);
    VirtualProtect(to, size, old, &old);
    FlushInstructionCache(GetCurrentProcess(), to, size);
#else
    const std::uintptr_t page = static_cast<std::uintptr_t>(sysconf(_SC_PAGESIZE)), first = address & ~(page - 1), length = address + size - first;
    if (mprotect(reinterpret_cast<void*>(first), length, PROT_READ | PROT_WRITE | PROT_EXEC)) return false;
    std::memcpy(to, bytes, size);
    mprotect(reinterpret_cast<void*>(first), length, PROT_READ | PROT_EXEC);
#endif
    return true;
}

#ifdef _WIN64
// Calls only reach 2 GB far, and libraries are loaded further away than that. This is a jump there
// from memory that is near enough.
inline std::uintptr_t stepping_stone(std::uintptr_t near_to, const void* target) {
    constexpr std::size_t size = 14;
    static std::uint8_t* next;
    static std::size_t left;
    if (left < size) {
        for (std::uintptr_t at = near_to & ~std::uintptr_t{0xFFFF}; at > near_to - 0x70000000; at -= 0x10000)
            if ((next = static_cast<std::uint8_t*>(VirtualAlloc(reinterpret_cast<void*>(at), 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE)))) break;
        if (!next) return 0;
        left = 0x1000;
    }
    const std::uint8_t jump[6] = {0xFF, 0x25};  // jmp [what follows]
    std::memcpy(next, jump, sizeof jump);
    std::memcpy(next + sizeof jump, &target, sizeof target);
    const auto stone = reinterpret_cast<std::uintptr_t>(next);
    next += size; left -= size;
    return stone;
}
#else
inline std::uintptr_t stepping_stone(std::uintptr_t, const void* target) { return reinterpret_cast<std::uintptr_t>(target); }
#endif

// Points an existing call or jump instruction somewhere else, if it is the one expected.
inline bool redirect_call(std::uintptr_t call, std::uintptr_t expected, const void* replacement) {
    const auto operand = call + 1;
    const auto instruction = memory<std::uint8_t>(call);
    if ((instruction != 0xE8 && instruction != 0xE9) || memory<std::uint32_t>(operand) != static_cast<std::uint32_t>(expected - (operand + 4))) return false;
    const auto target = stepping_stone(call, replacement);
    if (!target) return false;
    const auto distance = static_cast<std::uint32_t>(target - (operand + 4));
    return write_code(operand, &distance, sizeof distance);
}
