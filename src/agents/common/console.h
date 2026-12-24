// What players type: chat and console commands. Also the game log.
#pragma once
#include "common.h"
#include "scripts.h"

namespace {

// ---- chat ----

void __cdecl on_say(const char* text, const std::int32_t* entity, int to_team) {
    const int slot = *entity;  // an entity starts with its number, which for players is the slot
    if (slot < 0 || slot >= engine::max_clients() || events.size() >= max_events) return;
    if (engine::field<int>(engine::client(slot), engine::cl::is_bot)) return;
    auto line = one_line(text);
    line.erase(0, line.find_first_not_of(' '));
    if (!line.empty()) events.push_back("! " + std::to_string(engine::chan(engine::client(slot)).qport) + (to_team ? " team " : " all ") + line);
}

// ---- commands ----

// Those passed to the proxy. A deque, so their text stays put.
std::deque<std::string> commands;

void __cdecl on_player_command(int client_num) {
    if (client_num < 0 || client_num >= engine::max_clients() || events.size() >= max_events) return;
    std::string text = std::to_string(engine::chan(engine::client(client_num)).qport);
    for (int i = 0; i < engine::argc() && i < 10; ++i) text += std::string(" ") + engine::argv(i);
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    events.push_back(text.substr(0, 200));
}

// Game log from a position on; -1 for wherever it ends now. Text: the position to ask for next.
reply read_log(const request& r) {
    const std::string& from = r.arg;
    constexpr long long max_read = 256 * 1024;
    const std::string mod = engine::dvar_text("fs_game");
    const auto path = std::string(engine::dvar_text("fs_localAppData")) + "\\" + (mod.empty() ? "main" : mod) + "\\" + engine::dvar_text("g_log");
    const HANDLE file = CreateFileA(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE) return fail("no game log at " + path);
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    long long at = std::atoll(from.c_str());
    if (at < 0) at = size.QuadPart;
    if (at > size.QuadPart) at = 0;  // it was emptied
    reply out{true, "", std::vector<std::uint8_t>(static_cast<std::size_t>(std::min(size.QuadPart - at, max_read)))};
    LARGE_INTEGER start;
    start.QuadPart = at;
    DWORD read = 0;
    if (!out.payload.empty() && (!SetFilePointerEx(file, start, nullptr, FILE_BEGIN) || !ReadFile(file, out.payload.data(), out.payload.size(), &read, nullptr))) read = 0;
    CloseHandle(file);
    out.payload.resize(read);
    out.text = std::to_string(at + read);
    return out;
}

// Has a console command passed to the proxy when a player types it.
reply register_command(const request& r) {
    const std::string& name = r.arg;
    if (name.empty() || name.size() > 32 || name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") != std::string::npos) return fail("bad command name");
    if (std::find(commands.begin(), commands.end(), name) != commands.end()) return {true, "", {}};
    commands.push_back(name);
    host->commands()->add(commands.back().c_str(), on_player_command);
    return {true, "", {}};
}

reply take_events(const request&) {
    reply out{true, "", {}};
    for (const auto& e : events) { out.payload.insert(out.payload.end(), e.begin(), e.end()); out.payload.push_back('\n'); }
    events.clear();
    return out;
}

void offer_console() {
    requests["events"] = take_events;
    requests["register"] = register_command;
    requests["log"] = read_log;
    if (!engine::hook_chat(on_say)) host->log()->warn("plulocity: plugins will not see all chat");
}

}  // namespace
