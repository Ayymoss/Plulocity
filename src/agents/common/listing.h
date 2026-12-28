// Reports the proxy's network-wide players and slots in the server's own heartbeat. Only for a game where the proxy cannot
// register the network itself, as a server has to be logged in for players to get in: Black Ops multiplayer.
//
// Plutonium keeps what it reports in one record and turns it into a request through a
// virtual function, on a background thread. This wraps that function and, only while it
// runs, has the record's accessor hand it a private copy holding the proxy's figures. The
// real record is never written to. Offsets are for r5417. If anything differs, nothing is
// touched and the server keeps reporting itself. Plutonium has one build for all its games, so
// this is the same for each.
#pragma once
#include <windows.h>

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#include "common.h"

namespace listing {

// Plutonium's std::string (MSVC, 32-bit) and player entry, as the heartbeat reads them.
struct text {
    union { char small[16]; const char* large; } name;
    std::uint32_t length, capacity;
};
struct entry : text { std::int32_t id, ping; };
static_assert(sizeof(entry) == 0x20);

// Refers to `value`, which has to outlive every use of `to`.
inline void set_text(text& to, const std::string& value) {
    to.length = value.size();
    if (to.length < 16) { std::memset(to.name.small, 0, 16); std::memcpy(to.name.small, value.data(), to.length); to.capacity = 15; }
    else { to.name.large = value.c_str(); to.capacity = to.length; }
}

struct player { std::string name; int id, ping; };

constexpr DWORD max_age_ms = 30000;  // after this the proxy is presumed gone

inline std::mutex lock;
inline std::vector<player> players;
inline std::string map, mode;  // empty to leave the server's own
inline int slots;
inline DWORD updated_at;
inline std::uint8_t* record;
inline int reports;

constexpr std::size_t record_size = 0x140;
alignas(8) inline std::uint8_t copy[record_size];
inline volatile DWORD reading_copy;  // thread that is to be given the copy

inline void* __cdecl current_record() { return reading_copy == GetCurrentThreadId() ? copy : record; }
inline void* (__cdecl* record_source)() = current_record;
inline void* accessor_resume;

// Stands in for the accessor's "mov eax, record".
__attribute__((naked, used)) inline void accessor_hook() {
    asm volatile("pushl %%ecx\n\tpushl %%edx\n\tcall *%0\n\tpopl %%edx\n\tpopl %%ecx\n\tjmp *%1" : : "m"(record_source), "m"(accessor_resume));
}

// Debugging aid: writes out the fields the request was just built from. They are what is
// left in memory of its tree nodes, each a name, a type and a value.
inline std::string debug_file;
struct node { char name[16]; std::uint32_t length, capacity; std::uint8_t type, pad[7]; union { std::int64_t number; const entry* text; } value; };
static_assert(sizeof(node) == 40);

inline void save_fields() {
    FILE* out = std::fopen(debug_file.c_str(), "w");
    if (!out) return;
    MEMORY_BASIC_INFORMATION m;
    for (std::uint8_t* at = nullptr; VirtualQuery(at, &m, sizeof m); at = static_cast<std::uint8_t*>(m.BaseAddress) + m.RegionSize) {
        if (m.State != MEM_COMMIT || m.Type != MEM_PRIVATE || !(m.Protect & (PAGE_READWRITE | PAGE_EXECUTE_READWRITE)) || m.Protect & PAGE_GUARD || m.RegionSize > (64u << 20)) continue;
        for (std::uint32_t o = 0; o + sizeof(node) <= m.RegionSize; o += 8) {
            const auto& n = *reinterpret_cast<const node*>(at + o);
            if (n.capacity != 15 || n.length > 15) continue;
            for (const char* name : {"maxplayers", "bots", "map", "gametype", "username", "id", "ping", "port"}) {
                if (n.length != std::strlen(name) || std::memcmp(n.name, name, n.length + 1)) continue;
                if (n.type == 5) std::fprintf(out, "%s = %lld\n", name, n.value.number);
                if (n.type != 3 || IsBadReadPtr(n.value.text, 24) || n.value.text->length > 64) continue;
                const auto* text = n.value.text->capacity > 15 ? n.value.text->name.large : n.value.text->name.small;
                if (!IsBadReadPtr(text, n.value.text->length)) std::fprintf(out, "%s = \"%.*s\"\n", name, static_cast<int>(n.value.text->length), text);
            }
        }
    }
    std::fclose(out);
}

using build_t = void*(__fastcall*)(void* self, void* edx, void* result);
inline build_t original;

inline void* __fastcall build(void* self, void* edx, void* result) {
    std::lock_guard guard(lock);
    if (!slots || GetTickCount() - updated_at > max_age_ms) return original(self, edx, result);

    std::vector<entry> entries;
    entries.reserve(players.size());
    for (const auto& p : players) {
        entry e{};
        set_text(e, p.name);
        e.id = p.id;
        e.ping = p.ping;
        entries.push_back(e);
    }

    // A byte copy will do: the function only reads, and nothing here is destroyed.
    std::memcpy(copy, record, record_size);
    auto& range = *reinterpret_cast<entry*(*)[2]>(copy + 0xDC);
    range[0] = entries.data();
    range[1] = entries.data() + entries.size();
    *reinterpret_cast<std::uint16_t*>(copy + 0xE8) = static_cast<std::uint16_t>(slots);

    if (!map.empty()) set_text(*reinterpret_cast<text*>(copy + 0xAC), map);
    if (!mode.empty()) set_text(*reinterpret_cast<text*>(copy + 0xC4), mode);

    reading_copy = GetCurrentThreadId();
    void* const out = original(self, edx, result);
    reading_copy = 0;
    ++reports;
    if (!debug_file.empty()) save_fields();
    return out;
}

// Returns what did not match, or null.
inline const char* install() {
    // Plutonium is linked together with the game's fixed address range, so it cannot move.
    auto* const base = reinterpret_cast<std::uint8_t*>(0x12400000);
    const auto matches = [&](std::uint32_t offset, const void* bytes, std::size_t size) {
        MEMORY_BASIC_INFORMATION m;
        return VirtualQuery(base + offset, &m, sizeof m) && m.State == MEM_COMMIT &&
               !(m.Protect & (PAGE_NOACCESS | PAGE_GUARD)) && !std::memcmp(base + offset, bytes, size);
    };

    auto* const slot = reinterpret_cast<void**>(base + 0x531D10);
    void* const expected = base + 0xAE0150;
    const std::uint8_t reads_players[] = {0x8B, 0xB0, 0xE0, 0, 0, 0, 0x8B, 0xB8, 0xDC, 0, 0, 0};
    const std::uint8_t reads_slots[] = {0x0F, 0xB7, 0x80, 0xE8, 0, 0, 0};
    if (!matches(0x5321B4, "/api/servers/", 14)) return "address";
    if (!matches(0x37D2AC, "maxplayers", 11)) return "field name";
    if (!matches(0x531D10, &expected, 4)) return "function table";
    if (!matches(0xAE0399, reads_players, sizeof reads_players)) return "player list";
    if (!matches(0xAE0502, reads_slots, sizeof reads_slots)) return "slot count";
    const std::uint8_t after_accessor[] = {0x8B, 0x4D, 0xF4, 0x64, 0x89, 0x0D};
    if (!matches(0xACE73E, "\xB8", 1) || !matches(0xACE743, after_accessor, sizeof after_accessor)) return "record";

    record = *reinterpret_cast<std::uint8_t**>(base + 0xACE73F);
    original = reinterpret_cast<build_t>(expected);
    accessor_resume = base + 0xACE743;

    std::uint8_t jump[5] = {0xE9};
    const auto distance = reinterpret_cast<std::uint32_t>(&accessor_hook) - reinterpret_cast<std::uint32_t>(accessor_resume);
    std::memcpy(jump + 1, &distance, 4);
    void* const replacement = reinterpret_cast<void*>(&build);
    const auto write = [](void* to, const void* from, std::size_t size) {
        DWORD old;
        if (!VirtualProtect(to, size, PAGE_EXECUTE_READWRITE, &old)) return false;
        std::memcpy(to, from, size);
        VirtualProtect(to, size, old, &old);
        FlushInstructionCache(GetCurrentProcess(), to, size);
        return true;
    };
    // The accessor alone changes nothing, so it goes first.
    if (!write(base + 0xACE73E, jump, sizeof jump) || !write(slot, &replacement, sizeof replacement)) { original = nullptr; return "memory is protected"; }
    return nullptr;
}

}  // namespace listing

namespace {

// The network's slots, then lines: map text, mode text (either may be empty, to leave the
// server's own), then "<id> <ping> <name>" per player.
reply set_listing(const request& r) {
    const auto& slots = r.arg; const auto& payload = r.payload;
    if (!listing::original) return fail("listing is not enabled on this server");
    std::vector<std::string> lines;
    const std::string text(payload.begin(), payload.end());
    for (std::size_t at = 0, end; (end = text.find('\n', at)) != std::string::npos; at = end + 1) lines.push_back(text.substr(at, end - at));
    if (lines.size() < 2) return fail("malformed listing");

    std::vector<listing::player> players;
    for (std::size_t i = 2; i < lines.size(); ++i) {
        listing::player p{};
        char id[17];
        int name = 0;
        if (std::sscanf(lines[i].c_str(), "%16s %d %n", id, &p.ping, &name) != 2 || !name) return fail("malformed player");
        // Where a game has long ids, the account's number is the lower half of them.
        p.id = std::strlen(id) == 16 ? static_cast<int>(std::strtoull(id, nullptr, 16)) : std::atoi(id);
        p.name = lines[i].substr(name);
        players.push_back(std::move(p));
    }
    std::lock_guard guard(listing::lock);
    listing::players = std::move(players);
    listing::map = lines[0].substr(0, 64);
    listing::mode = lines[1].substr(0, 64);
    listing::slots = std::min(std::max(std::atoi(slots.c_str()), 0), 32767);
    listing::updated_at = GetTickCount();
    return {true, "reported " + std::to_string(listing::reports) + " times", {}};
}

void offer_listing() {
    requests["listing"] = set_listing;
    listing::debug_file = env("PLULOCITY_LISTING_DEBUG_FILE");
    if (const char* mismatch = listing::install())
        host->log()->warn((std::string("plulocity: this Plutonium version is not known (") + mismatch + "), so the listing is left as it is").c_str());
    else host->log()->info("plulocity: listing for the whole network");
}

}  // namespace
