// What players type: chat and console commands. Also the game log.
#pragma once
#include "common.h"
#include "scripts.h"

namespace {

// ---- chat ----

void __cdecl on_say(const char* text, const std::int32_t* entity, int to_team) {
    const int slot = *entity;  // an entity starts with its number, which for players is the slot
    if (slot < 0 || slot >= t4::max_clients() || events.size() >= max_events) return;
    if (t4::field<int>(t4::client(slot), t4::cl::is_bot)) return;
    auto line = one_line(text);
    line.erase(0, line.find_first_not_of(' '));
    if (!line.empty()) events.push_back("! " + std::to_string(t4::chan(t4::client(slot)).qport) + (to_team ? " team " : " all ") + line);
}

const std::uint32_t say_target = t4::say;
void(__cdecl* say_listener)(const char*, const std::int32_t*, int) = on_say;

// Called in place of the engine function, and goes on to it with everything as it was.
extern "C" __attribute__((naked, used)) void say_hook() {
    asm volatile("pushl %%eax\n\tpushl 12(%%esp)\n\tpushl 12(%%esp)\n\tpushl 8(%%esp)\n\tcall *%0\n\taddl $12, %%esp\n\tpopl %%eax\n\tjmp *%1"
                 : : "m"(say_listener), "m"(say_target));
}

// ---- commands ----

// Those passed to the proxy. A deque, so their text stays put.
std::deque<std::string> commands;

void __cdecl on_player_command(int client_num) {
    if (client_num < 0 || client_num >= t4::max_clients() || events.size() >= max_events) return;
    std::string text = std::to_string(t4::chan(t4::client(client_num)).qport);
    for (int i = 0; i < t4::argc() && i < 10; ++i) text += std::string(" ") + t4::argv(i);
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    events.push_back(text.substr(0, 200));
}

// Game log from a position on; -1 for wherever it ends now. Text: the position to ask for next.
reply read_log(const std::string& from) {
    constexpr long long max_read = 256 * 1024;
    const std::string mod = t4::dvar_text("fs_game");
    const auto path = std::string(t4::dvar_text("fs_localAppData")) + "\\" + (mod.empty() ? "main" : mod) + "\\" + t4::dvar_text("g_log");
    const HANDLE file = CreateFileA(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE) return fail("no game log at " + path);
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    long long at = std::atoll(from.c_str());
    if (at < 0) at = size.QuadPart;
    if (at > size.QuadPart) at = 0;  // it was emptied
    reply r{true, "", std::vector<std::uint8_t>(static_cast<std::size_t>(std::min(size.QuadPart - at, max_read)))};
    LARGE_INTEGER start;
    start.QuadPart = at;
    DWORD read = 0;
    if (!r.payload.empty() && (!SetFilePointerEx(file, start, nullptr, FILE_BEGIN) || !ReadFile(file, r.payload.data(), r.payload.size(), &read, nullptr))) read = 0;
    CloseHandle(file);
    r.payload.resize(read);
    r.text = std::to_string(at + read);
    return r;
}

// Has a console command passed to the proxy when a player types it.
reply register_command(const std::string& name) {
    if (name.empty() || name.size() > 32 || name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") != std::string::npos) return fail("bad command name");
    if (std::find(commands.begin(), commands.end(), name) != commands.end()) return {true, "", {}};
    commands.push_back(name);
    host->commands()->add(commands.back().c_str(), on_player_command);
    return {true, "", {}};
}

}  // namespace
