// Reports the proxy's network-wide players and slots in the server's own heartbeat. Only for a game where the proxy cannot
// register the network itself, as a server has to be logged in for players to get in: Black Ops multiplayer.
//
// Plutonium keeps what it reports in one record and turns it into a request through a
// virtual function, on a background thread. This wraps that function and, only while it
// runs, has the record's accessor hand it a private copy holding the proxy's figures. The
// real record is never written to. Where they are comes from the code, which is found by its
// form, as revisions move it: seen in r5417 and r5419. If anything differs, nothing is touched
// and the server keeps reporting itself. Plutonium has one build for all its games, so this is
// the same for each.
#pragma once
#include <windows.h>

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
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

using code = const std::uint8_t*;
inline code target(code call) { return call + 5 + *reinterpret_cast<const std::int32_t*>(call + 1); }

// Every place with these bytes, in hex, where "?" is any.
inline std::vector<code> find(const char* form, code from, code to) {
    std::vector<int> bytes;
    for (const char* c = form; *c;) {
        if (*c == ' ') { ++c; continue; }
        if (*c == '?') { bytes.push_back(-1); ++c; continue; }
        char* end;
        bytes.push_back(static_cast<int>(std::strtol(c, &end, 16)));
        c = end;
    }
    std::vector<code> out;
    for (; (from = std::search(from, to, bytes.begin(), bytes.end(), [](std::uint8_t is, int wanted) { return wanted < 0 || is == wanted; })) != to; ++from) out.push_back(from);
    return out;
}

// The only such place, or null.
inline code only(const std::vector<code>& places) { return places.size() == 1 ? places[0] : nullptr; }

struct place { void** slot; code function, accessor, load; };  // load is the accessor's "mov eax, record"

// Returns what did not match, or null.
inline const char* find_place(place& p) {
    // Plutonium is linked together with the game's fixed address range, so it cannot move.
    const auto everywhere = [](auto search) {
        std::vector<code> out;
        MEMORY_BASIC_INFORMATION m;
        for (std::uintptr_t at = 0x12400000; at < 0x13000000 && VirtualQuery(reinterpret_cast<void*>(at), &m, sizeof m); at = reinterpret_cast<std::uintptr_t>(m.BaseAddress) + m.RegionSize) {
            if (m.State != MEM_COMMIT || m.Protect & (PAGE_NOACCESS | PAGE_GUARD)) continue;
            const auto found = search(reinterpret_cast<code>(at), static_cast<code>(m.BaseAddress) + m.RegionSize);
            out.insert(out.end(), found.begin(), found.end());
        }
        return only(out);
    };
    const auto form = [&](const char* bytes) { return everywhere([&](code from, code to) { return find(bytes, from, to); }); };

    const code address = form("2F 61 70 69 2F 73 65 72 76 65 72 73 2F 00");  // "/api/servers/"
    if (!address) return "address";

    // Each field is read from the record right after the accessor is called. The players: call; xorps; mov; movq; push; two reads.
    const code players_at = form("E8 ? ? ? ? 0F 57 C0 C6 85 ? ? ? ? 02 66 0F D6 85 ? ? ? ? 6A 0C 8B B0 E0 00 00 00 8B B8 DC 00 00 00");
    constexpr std::size_t before = 0x400, size = 0x600;
    if (!players_at || !is_there(players_at - before, before + size)) return "player list";
    // push ebp; mov ebp, esp; push -1; push handler; mov eax, fs:[0]; push eax; sub esp, much
    const auto starts = find("55 8B EC 6A FF 68 ? ? ? ? 64 A1 00 00 00 00 50 81 EC", players_at - before, players_at);
    if (starts.empty()) return "function";
    p.function = starts.back();

    const auto within = [&](const char* bytes) { return only(find(bytes, p.function, p.function + size)); };
    // call; add eax, where it is
    const code map_at = within("E8 ? ? ? ? 05 AC 00 00 00"), mode_at = within("E8 ? ? ? ? 05 C4 00 00 00");
    if (!map_at || !mode_at) return "map and mode";
    const code slots_at = within("E8 ? ? ? ? 0F 57 C0 C6 85 ? ? ? ? 00 66 0F D6 85 ? ? ? ? 0F B7 80 E8 00 00 00");
    if (!slots_at || slots_at < players_at) return "slot count";
    const code name = only(find("F3 0F 7E 05", slots_at - 0x40, slots_at));  // movq xmm0, [name]
    const char* const field = name ? *reinterpret_cast<const char* const*>(name + 4) : nullptr;
    if (!field || !is_there(field, 11) || std::memcmp(field, "maxplayers", 11)) return "field name";

    // mov eax, record; mov ecx, [ebp - 12]; mov fs:[0], ecx; pop ecx; mov esp, ebp; pop ebp; ret
    p.accessor = target(players_at);
    if (target(map_at) != p.accessor || target(mode_at) != p.accessor || target(slots_at) != p.accessor || !is_there(p.accessor, 0x80)) return "record";
    p.load = only(find("B8 ? ? ? ? 8B 4D F4 64 89 0D 00 00 00 00 59 8B E5 5D C3", p.accessor, p.accessor + 0x80));
    if (!p.load || !is_there(*reinterpret_cast<std::uint8_t* const*>(p.load + 1), record_size)) return "record";

    // The one before it in the table makes the address that the request goes to.
    const code slot = everywhere([&](code from, code to) {
        std::vector<code> out;
        for (; to - from >= 4; from += 4) if (*reinterpret_cast<const code*>(from) == p.function) out.push_back(from);
        return out;
    });
    if (!slot || !is_there(slot - 4, 8)) return "function table";
    const code other = *reinterpret_cast<const code*>(slot - 4);
    std::uint8_t pushes_address[5] = {0x68};
    std::memcpy(pushes_address + 1, &address, 4);
    if (!is_there(other, 0x100) || std::search(other, other + 0x100, pushes_address, pushes_address + 5) == other + 0x100) return "function table";
    p.slot = reinterpret_cast<void**>(const_cast<std::uint8_t*>(slot));
    return nullptr;
}

// Returns what did not match, or null.
inline const char* install() {
    place p{};
    if (const char* mismatch = find_place(p)) return mismatch;
    auto* const load = const_cast<std::uint8_t*>(p.load);
    record = *reinterpret_cast<std::uint8_t**>(load + 1);
    original = reinterpret_cast<build_t>(const_cast<std::uint8_t*>(p.function));
    accessor_resume = load + 5;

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
    if (!write(load, jump, sizeof jump) || !write(p.slot, &replacement, sizeof replacement)) { original = nullptr; return "memory is protected"; }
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
        p.id = std::strlen(id) > 11 ? static_cast<int>(std::strtoull(id, nullptr, 16)) : std::atoi(id);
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

constexpr char listing_entry[] = "the entry in the server list";
void offer_listing() {
    requests["listing"] = set_listing;
    listing::debug_file = env("PLULOCITY_LISTING_DEBUG_FILE");
    if (const char* mismatch = listing::install())
        needs(false, std::string(listing_entry) + " (" + mismatch + ")", (std::string("plulocity: this Plutonium version is not known (") + mismatch + "), so the listing is left as it is").c_str());
    else host->log()->info("plulocity: listing for the whole network");
}

}  // namespace
