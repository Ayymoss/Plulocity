// A server that is told to quit says so to its players, and their games go back to the main menu. Behind a proxy they are moved to
// another server instead, or taken back in by this one, as after a crash. So nobody hears of it. The proxy could not keep it from
// them: it goes out within their connections, scrambled like all else. A kick, or a map that is ended, still says what it is.
#pragma once
#include "proxy_link.h"

namespace {

std::uintptr_t shut_down, goodbye;
std::string without_goodbye;  // what is put there for that

// Some games hang while they quit, for 20 seconds or for good. All the while the agent would say that the server is there and loads
// a map, and its players would wait for it.
void hang_up(int) {
    std::this_thread::sleep_for(std::chrono::milliseconds(200));  // for the last lines of the log
    is_leaving = true;
}

// However it was told to: by a proxy, by RCON or in its console. The code that is changed is not needed again.
void __cdecl on_quit(const char* why) {
    write_code(goodbye, without_goodbye.data(), without_goodbye.size());
    in_background(hang_up, 0);
    reinterpret_cast<void(__cdecl*)(const char*)>(shut_down)(why);
}

[[maybe_unused]] std::uintptr_t function_called_at(std::uintptr_t call) { return call + 5 + memory<std::int32_t>(call + 1); }
constexpr char thrown_out[] = "plulocity: players are thrown out if this server is told to quit";

// Where the game's command "quit" shuts the server down, and what to put where in there, so that it leaves out the goodbye.
[[maybe_unused]] void offer_quiet_quit(std::uintptr_t quit_call, std::uintptr_t where, std::string_view put) {
    shut_down = function_called_at(quit_call);
    goodbye = where;
    without_goodbye = put;
    if (!redirect_call(quit_call, shut_down, reinterpret_cast<const void*>(&on_quit))) host->log()->warn(thrown_out);
}

// The same where the goodbye is a function of its own, which then only returns.
constexpr std::string_view only_return = "\xC3";
[[maybe_unused]] void offer_quiet_quit(std::uintptr_t quit_call, std::uintptr_t goodbye_call) { offer_quiet_quit(quit_call, function_called_at(goodbye_call), only_return); }

}  // namespace
