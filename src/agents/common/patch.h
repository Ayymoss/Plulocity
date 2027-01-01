// Reading the game's memory, and changing which function a call in it goes to.
#pragma once
#include <cstdint>
#include <cstring>
#include <string>

#include "platform.h"

// How ids are told apart: 11 is the longest number of 32 bits with a sign.
namespace engine { inline bool is_hexadecimal(const std::string& id) { return id.size() > 11; } }

// Whether a number can count messages, commands or pieces. The bits above say something else in some games.
namespace engine { constexpr std::int32_t most_counted = 1 << 28; inline bool is_count(std::int64_t n) { return n >= 0 && n < most_counted; } }

// The number that a player's packets have has 16 bits. Most games read it with a sign, and then half of all people have a negative one.
namespace engine { inline bool is_qport(std::int32_t n) { return n >= -0x8000 && n <= 0xFFFF; } }

template <typename T> T& memory(std::uintptr_t address) { return *reinterpret_cast<T*>(address); }

#ifdef _WIN32
// Whether there is anything to read. For what lies in somebody else's part of the process, such as Plutonium's, which may be a
// build that has something else there, or nothing.
inline bool is_there(const void* at, std::size_t size) {
    MEMORY_BASIC_INFORMATION m;
    for (auto from = reinterpret_cast<std::uintptr_t>(at), to = from + size; from < to; from = reinterpret_cast<std::uintptr_t>(m.BaseAddress) + m.RegionSize)
        if (to < from || !VirtualQuery(reinterpret_cast<void*>(from), &m, sizeof m) || m.State != MEM_COMMIT || m.Protect & (PAGE_NOACCESS | PAGE_GUARD)) return false;
    return true;
}
#endif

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
    // It stays writable: another add-on may go on changing code of its own beside this, without asking first.
    if (mprotect(reinterpret_cast<void*>(first), length, PROT_READ | PROT_WRITE | PROT_EXEC)) return false;
    std::memcpy(to, bytes, size);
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

#ifndef _WIN64
// Has a function go to another one, which can still call it through what this returns. Its first instructions have to be
// the expected ones, five bytes or more, and must not depend on where they are. Null if that is not so.
inline void* replace_function(std::uintptr_t function, const void* replacement, const std::uint8_t* first, std::size_t size) {
    constexpr std::size_t jump_size = 5;
    if (size < jump_size || std::memcmp(reinterpret_cast<const void*>(function), first, size)) return nullptr;
#ifdef _WIN32
    auto* const original = static_cast<std::uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    if (!original) return nullptr;
#else
    void* const page = mmap(nullptr, 0x1000, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (page == MAP_FAILED) return nullptr;
    auto* const original = static_cast<std::uint8_t*>(page);
#endif
    const auto jump = [](std::uint8_t* out, std::uintptr_t at, std::uintptr_t to) {
        const auto distance = static_cast<std::uint32_t>(to - (at + jump_size));
        out[0] = 0xE9;
        std::memcpy(out + 1, &distance, sizeof distance);
    };
    std::memcpy(original, first, size);
    jump(original + size, reinterpret_cast<std::uintptr_t>(original) + size, function + size);
    std::uint8_t there[jump_size];
    jump(there, function, reinterpret_cast<std::uintptr_t>(replacement));
    return write_code(function, there, sizeof there) ? original : nullptr;
}
#endif

// Whether a call or jump instruction is there, and goes where it is expected to.
inline bool goes_to(std::uintptr_t call, std::uintptr_t expected) {
    const auto instruction = memory<std::uint8_t>(call);
    return (instruction == 0xE8 || instruction == 0xE9) && memory<std::uint32_t>(call + 1) == static_cast<std::uint32_t>(expected - (call + 5));
}

// Points it somewhere else, if it is the one expected.
inline bool redirect_call(std::uintptr_t call, std::uintptr_t expected, const void* replacement) {
    const auto operand = call + 1;
    if (!goes_to(call, expected)) return false;
    const auto target = stepping_stone(call, replacement);
    if (!target) return false;
    const auto distance = static_cast<std::uint32_t>(target - (operand + 4));
    return write_code(operand, &distance, sizeof distance);
}
