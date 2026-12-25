// What players type: chat and console commands. Also the game log.
#pragma once
#include "common.h"

namespace {

// ---- chat ----

void __cdecl on_say(const char* text, const std::int32_t* entity, int to_team) {
    const int slot = *entity;  // an entity starts with its number, which for players is the slot
    if (slot < 0 || slot >= engine::max_clients() || events.size() >= max_events) return;
    if (!engine::is_person(engine::client(slot))) return;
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
    const std::string home = engine::dvar_text(engine::home_path_dvar), name = engine::dvar_text("g_log"), path = home + separator + (mod.empty() ? "main" : mod) + separator + name;
    std::FILE* file = std::fopen(path.c_str(), "rb");
    if (!file) file = std::fopen((home + separator + name).c_str(), "rb");  // Modern Warfare 3 has no folder in between
    if (!file) return fail("no game log at " + path);
    std::fseek(file, 0, SEEK_END);
    const long long size = std::ftell(file);
    long long at = std::atoll(from.c_str());
    if (at < 0) at = size;
    if (at > size) at = 0;  // it was emptied
    reply out{true, "", std::vector<std::uint8_t>(static_cast<std::size_t>(std::min(size - at, max_read)))};
    std::fseek(file, static_cast<long>(at), SEEK_SET);
    out.payload.resize(std::fread(out.payload.data(), 1, out.payload.size(), file));
    std::fclose(file);
    out.text = std::to_string(at + static_cast<long long>(out.payload.size()));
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
