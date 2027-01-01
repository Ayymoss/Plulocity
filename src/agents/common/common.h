// What the parts of the agent share. They are all compiled as one, from the game's agent.cpp.
#pragma once
#include "platform.h"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <iterator>
#include <map>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

#include "engine.h"  // the game's own
#include "patch.h"
#include "plutonium.h"
#include "wire.h"

namespace {

// From the proxy, whose address is `from`. The rest is in Ask, in src/contract/link.proto.
struct request { std::string command, arg; std::vector<std::uint8_t> payload; std::string from, origin; std::uint64_t base; std::string who; bool is_certain; std::optional<std::int64_t> client; };  // see Ask in src/contract/link.proto
// What the proxy goes by if something was not done. The words are for people. See Cause in src/contract/link.proto.
enum class cause : std::uint64_t { other = 0, not_here = 1, still_loading = 2, not_yet = 3, loading_map = 4, server_full = 5, no_such_setting = 6 };
// is_later: it stays in the queue until the next frame, with all that came after it.
struct reply { bool ok; std::string text; std::vector<std::uint8_t> payload; cause what = cause::other; bool is_later = false; };

reply fail(std::string why, cause what = cause::other) { return {false, std::move(why), {}, what}; }
reply no_such_client() { return fail("no such client", cause::not_here); }

pluto::iinterface* host;
std::uint32_t started_at;  // tells the proxy when this is a new process

// Everything below is only touched from the thread that runs the server's frames, but for what says otherwise.

// What the proxy can ask for. Each part of the agent adds its own.
std::map<std::string, reply (*)(const request&)> requests;

int frame_number;

// What was looked for in the game, or in Plutonium, and is not where it should be: it may be another build. In words for people.
// A script can read the line: see scripts/try-update.
std::mutex missing_lock;
std::vector<std::string> missing;
std::atomic<bool> has_looked;  // for all of it

// Takes note of what was not found, and says what that means for the owner of the server, if it needs saying.
[[maybe_unused]] bool needs(bool found, const std::string& what, const char* advice = nullptr) {
    if (found) return true;
    {
        std::lock_guard guard(missing_lock);
        if (std::find(missing.begin(), missing.end(), what) == missing.end()) missing.push_back(what);
    }
    if (advice) host->log()->warn(advice);
    return false;
}

std::string self_check() {
    std::lock_guard guard(missing_lock);
    std::string out = "plulocity: self-check: ";
    for (const auto& what : missing) out += (&what == &missing[0] ? "not found: " : ", ") + what;
    return missing.empty() ? out + "all found" : out;
}

// The game is about to quit, and nobody may come any more. Set for good, by the server's own thread. See restart.h.
std::atomic<bool> is_stopping;

// For what must not go on without the agent: a server that takes anyone who finds it, under any name, is worse than none.
// Whatever starts it again can tell this from a crash. See restart.h.
[[noreturn, maybe_unused]] void stop_server(const char* why) {
    std::string text = std::string("plulocity: ") + why + ". The server stops, as anyone could join it past the proxy";
    if (!missing.empty()) text = self_check() + "\n" + text;
    if (host) host->log()->error(text.c_str());
    else std::fprintf(stderr, "%s\n", text.c_str());
    std::fflush(nullptr);
    if (const auto word = env("PLULOCITY_RESTART"); !word.empty()) leave_word(word + ".refused", text);
    std::this_thread::sleep_for(std::chrono::seconds(1));  // consoles are read by other programs
#ifdef _WIN32
    TerminateProcess(GetCurrentProcess(), 1);
    for (;;) {}
#else
    _exit(1);
#endif
}

// Called when a slot is empty or about to go to someone else, to forget its last player.
std::vector<void (*)(int slot)> on_vacant;

// Called when the game's scripts start anew, as for each map and in some games for each round.
std::vector<void (*)()> on_scripts_anew;

// The account that the proxy let them in as, by slot. 0 if nobody has checked. See logins.h.
std::uint32_t confirmed[64];
// For games whose servers find out by themselves, and not for everyone.
bool (*is_known_for_certain)(std::uint8_t* client) = [](std::uint8_t*) { return false; };

// An account's number is the lower half of a longer id, which is always written in hexadecimal.
[[maybe_unused]] std::uint32_t account_of(const std::string& id) {
    return static_cast<std::uint32_t>(engine::is_hexadecimal(id) ? std::strtoull(id.c_str(), nullptr, 16) : static_cast<std::uint64_t>(std::atoll(id.c_str())));
}

// Emulated players from the test tools, by slot.
bool synthetic[64];

// Players' own addresses, by slot. The engine only knows the proxy's.
char real_address[64][24];  // "1.2.3.4:28960", empty if not known
bool muted[64];            // what they say is kept from the others. By a plugin of the proxy, which says so again wherever they go

std::uint8_t* find_client(const std::string& id, int min_state) {
    const auto wanted = std::atoll(id.c_str());
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) >= min_state && engine::connection_id(c) == wanted) return c;
    }
    return nullptr;
}

constexpr std::size_t max_line = 1000;
std::string one_line(std::string text) {
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    return text.substr(0, max_line);
}

}  // namespace
