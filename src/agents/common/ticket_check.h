// Whether someone is who they say they are, in Plutonium's games. Their game gives them a ticket to log in with, and Plutonium
// itself knows whether that is genuine: a server asks it when someone joins. A server with -lan does not, so here the proxy has
// it asked. This calls what the server would, in the same way, and changes nothing of it.
//
// Where that is comes from the code that asks, which is found by its form. It is there four times, once for each game. If it is
// not, or does not answer as it should, this agent cannot check, and says so. It never lets anyone in by itself.
//
// A ticket is as good as a password for some minutes. It is never logged, and not kept.
#pragma once
#include "common.h"
#include "mbedtls/sha256.h"

namespace ticket {

// Their std::string and std::function, as their compiler lays them out.
struct text {
    union { char small[16]; const char* large; };
    std::uint32_t length, capacity;
    std::string_view view() const { return {capacity > 15 ? large : small, length}; }
};
static_assert(sizeof(text) == 24);

struct verdict { bool answered = false, valid = false; std::string reason, name; std::uint32_t account = 0; };

// What they are to call with the answer. It can come after we have stopped waiting, so it is shared.
struct callback { const void* const* functions; std::shared_ptr<verdict> to; };
extern const void* const callback_functions[6];
callback* __fastcall copy(callback* self, void*, void*) { return new callback{callback_functions, self->to}; }
void __fastcall answered(callback* self, void*, const std::uint8_t* result) {
    constexpr std::size_t reason_at = 0x4, account_at = 0x20, name_at = 0x24, longest = 128;
    auto& v = *self->to;
    if (result[0]) {
        v.account = memory<std::uint32_t>(reinterpret_cast<std::uintptr_t>(result) + account_at);
        v.name = reinterpret_cast<const text*>(result + name_at)->view().substr(0, longest);
    }
    else v.reason = one_line(std::string(reinterpret_cast<const text*>(result + reason_at)->view().substr(0, longest)));
    v.valid = result[0] != 0;
    v.answered = true;
}
const void* __fastcall nothing(callback*, void*) { return nullptr; }
void __fastcall discard(callback* self, void*, bool) { delete self; }
const void* const callback_functions[6] = {
    reinterpret_cast<const void*>(&copy), reinterpret_cast<const void*>(&copy), reinterpret_cast<const void*>(&answered),
    reinterpret_cast<const void*>(&nothing), reinterpret_cast<const void*>(&discard), reinterpret_cast<const void*>(&nothing)};
struct function { std::uint8_t room[0x24]; callback* held; };
static_assert(sizeof(function) == 0x28);

// The function that gives their services, which of the ticket service's own is the check, and the one that takes the callback.
struct place { std::uint32_t services = 0, check = 0, then = 0; bool operator==(const place&) const = default; };
place found;
bool usable;

using method = void*(__fastcall*)(void* self, void*);
using check_method = void*(__fastcall*)(void* self, void*, void* pending, const text* ticket);
template <typename T = method> T method_of(void* self, std::uint32_t offset) { return *reinterpret_cast<T*>(*static_cast<std::uint8_t**>(self) + offset); }

verdict ask(const std::string& ticket) {
    const auto v = std::make_shared<verdict>();
    text t{};
    t.length = ticket.size();
    if (t.length < sizeof t.small) { std::memcpy(t.small, ticket.data(), t.length); t.capacity = sizeof t.small - 1; }
    else { t.large = ticket.c_str(); t.capacity = t.length; }
    void* const services = reinterpret_cast<void*(__cdecl*)()>(found.services)();
    void* const service = method_of(services, 0)(services, nullptr);
    struct { void* task; long* uses; } pending{};
    method_of<check_method>(service, found.check)(service, nullptr, &pending, &t);
    function f{};
    f.held = new callback{callback_functions, v};
    reinterpret_cast<void(__fastcall*)(void*, void*, function*)>(found.then)(pending.task, nullptr, &f);
    delete f.held;
    // Letting go of a std::shared_ptr of theirs.
    if (pending.uses && InterlockedDecrement(pending.uses + 1) == 0) {
        method_of(pending.uses, 0)(pending.uses, nullptr);
        if (InterlockedDecrement(pending.uses + 2) == 0) method_of(pending.uses, 4)(pending.uses, nullptr);
    }
    return *v;
}

// call services; mov ecx, eax; mov edx, [eax]; mov eax, [edx]; call eax; mov ecx, [eax]; mov edx, [ecx + check]; lea; push;
// lea; push; mov ecx, eax; call edx. A little later: push eax; mov ecx, esi; call then.
bool read_place(const std::uint8_t* at, const std::uint8_t* end, place& p) {
    constexpr std::uint8_t first[] = {0x8B, 0xC8, 0x8B, 0x10, 0x8B, 0x02, 0xFF, 0xD0, 0x8B, 0x08, 0x8B, 0x51}, last[] = {0x8B, 0xC8, 0xFF, 0xD2}, then[] = {0x50, 0x8B, 0xCE, 0xE8};
    constexpr std::ptrdiff_t longest = 0x200;
    if (end - at < longest || *at != 0xE8 || std::memcmp(at + 5, first, sizeof first)) return false;
    const auto target = [](const std::uint8_t* call) { return static_cast<std::uint32_t>(reinterpret_cast<std::uintptr_t>(call) + 5 + memory<std::int32_t>(reinterpret_cast<std::uintptr_t>(call + 1))); };
    const std::uint8_t* c = at + 5 + sizeof first;
    p.services = target(at);
    p.check = *c++;
    for (int i = 0; i < 2; ++i) {  // lea register, [ebp + distance]; push register
        if (c[0] != 0x8D || (c[1] & 0x47) != (c[1] & 0x40 ? 0x45 : 0x05) || !(c[1] & 0xC0) || (c[1] & 0xC0) == 0xC0) return false;
        const int reg = c[1] >> 3 & 7;
        c += c[1] & 0x40 ? 3 : 6;
        if (*c++ != 0x50 + reg) return false;
    }
    if (std::memcmp(c, last, sizeof last)) return false;
    const auto* const call = std::search(c, at + longest - 8, std::begin(then), std::end(then));
    if (call == at + longest - 8) return false;
    p.then = target(call + 3);
    return true;
}

bool find() {
    std::vector<place> places;
    MEMORY_BASIC_INFORMATION m;
    for (std::uintptr_t at = 0x12400000; at < 0x13000000 && VirtualQuery(reinterpret_cast<void*>(at), &m, sizeof m); at = reinterpret_cast<std::uintptr_t>(m.BaseAddress) + m.RegionSize) {
        if (m.State != MEM_COMMIT || m.Protect & (PAGE_NOACCESS | PAGE_GUARD) || !(m.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) continue;
        const auto* const end = static_cast<const std::uint8_t*>(m.BaseAddress) + m.RegionSize;
        for (const auto* c = reinterpret_cast<const std::uint8_t*>(at); (c = static_cast<const std::uint8_t*>(std::memchr(c, 0xE8, end - c))); ++c)
            if (place p; read_place(c, end, p)) places.push_back(p);
    }
    constexpr std::size_t games = 4;
    if (places.size() != games || std::count(places.begin(), places.end(), places[0]) != games || places[0].check % 4) return false;
    const auto is_code = [&](std::uint32_t at) { return VirtualQuery(reinterpret_cast<void*>(at), &m, sizeof m) && m.State == MEM_COMMIT && m.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY); };
    found = places[0];
    return is_code(found.services) && is_code(found.then);
}

// Which Plutonium this is, by its program.
std::string build() {
    wchar_t path[1024];
    const DWORD length = GetModuleFileNameW(nullptr, path, 1024);
    FILE* const in = length && length < 1024 ? _wfopen(path, L"rb") : nullptr;
    if (!in) return "";
    std::vector<std::uint8_t> bytes(1 << 16);
    std::uint8_t hash[32];
    mbedtls_sha256_context c;
    mbedtls_sha256_init(&c);
    mbedtls_sha256_starts(&c, 0);
    for (std::size_t n; (n = std::fread(bytes.data(), 1, bytes.size(), in));) mbedtls_sha256_update(&c, bytes.data(), n);
    std::fclose(in);
    mbedtls_sha256_finish(&c, hash);
    mbedtls_sha256_free(&c);
    std::string out;
    for (const auto b : hash) { char two[3]; std::snprintf(two, sizeof two, "%02x", b); out += two; }
    return out;
}

// Beside the agent.
std::wstring note_path() {
    HMODULE self = nullptr;
    wchar_t own[1024];
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&note_path), &self)) return L"";
    const DWORD length = GetModuleFileNameW(self, own, 1024);
    return length && length < 1024 ? std::wstring(own) + L".trying" : L"";
}

// Once, in the first frame. Trying it on a build where it is not what it looks like may crash the server. That must not
// happen again and again, so there is a note while it goes on, which only a crash leaves behind.
void try_out() {
    const auto path = note_path();
    const auto now = build();
    std::string before(65, '\0');
    if (FILE* in = path.empty() ? nullptr : _wfopen(path.c_str(), L"rb")) { before.resize(std::fread(before.data(), 1, before.size(), in)); std::fclose(in); }
    const char* why = "in a way this agent does not know";
    if (before == now) why = "in a way that stopped this server when it was last tried";
    else if (find()) {
        FILE* const out = path.empty() ? nullptr : _wfopen(path.c_str(), L"wb");
        if (out) { std::fwrite(now.data(), 1, now.size(), out); std::fclose(out); }
        std::string made_up(512, '\0');
        std::random_device random;
        for (auto& ch : made_up) ch = "0123456789abcdef"[random() & 15];
        usable = true;
        for (const auto& t : {std::string(), made_up}) { const auto v = ask(t); usable &= v.answered && !v.valid && !v.reason.empty(); }
        if (out) DeleteFileW(path.c_str());
        if (usable) return;
    }
    host->log()->error((std::string("plulocity: this build of Plutonium checks who players are ") + why + ". Without another server that can, nobody new gets in. Update the proxy and restart the servers").c_str());
}

// The payload is a CheckTicket, and the answer a CheckedTicket.
reply check(const request& r) {
    constexpr int most = 4;  // for each frame. Each takes up to 0.7 ms
    static int in_this_frame, last_frame;
    if (!usable) return fail("cannot check");
    if (frame_number != last_frame) { last_frame = frame_number; in_this_frame = 0; }
    if (++in_this_frame > most) return {false, "", {}, true};
    std::string ticket;
    for (wire::reader a({reinterpret_cast<const char*>(r.payload.data()), r.payload.size()}); a.next();) if (a.field == 1) ticket = a.text;
    const auto v = ask(ticket);
    SecureZeroMemory(ticket.data(), ticket.size());
    if (!v.answered) return fail("no answer");
    wire::writer w;
    w.number(1, v.valid).text(2, v.reason).number(3, v.account).text(4, v.name);
    return {true, "", {w.out.begin(), w.out.end()}};
}

}  // namespace ticket
