// What players type: chat and console commands. Also the game log.
#pragma once
#include "common.h"

namespace {

// ---- commands ----

// Those passed to the proxy. A deque, so their text stays put.
std::deque<std::string> commands;

void pass_command(int client_num, const std::string& line) {
    if (client_num < 0 || client_num >= engine::max_clients() || events.size() >= max_events) return;
    std::string text = std::to_string(engine::connection_id(engine::client(client_num))) + " " + line;
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    events.push_back(text.substr(0, 200));
}

void __cdecl on_player_command(int client_num) {
    std::string line;
    for (int i = 0; i < engine::argc() && i < 10; ++i) line += (i ? " " : "") + std::string(engine::argv(i));
    pass_command(client_num, line);
}

// "/server bravo" in the chat does the same as in the console. True if it was a command. Plutonium shows nobody what
// starts with a slash, and logs it without. Black Ops III's console keeps commands it does not know to itself.
bool take_command_from_chat(int slot, const std::string& text) {
    if (text.empty() || text[0] != '/') return false;
    const auto line = text.substr(1);
    if (std::find(commands.begin(), commands.end(), line.substr(0, line.find(' '))) == commands.end()) return false;
    pass_command(slot, line);
    return true;
}

// The same before the server looks at what was typed, for those that keep a slash in the chat to themselves.
[[maybe_unused]] bool take_command_from_say(int slot) {
    const std::string name = engine::argv(0);
    if (name != "say" && name != "say_team") return false;
    std::string text;
    for (int i = 1; i < engine::argc(); ++i) text += (i > 1 ? " " : "") + std::string(engine::argv(i));
    text = one_line(text.c_str());  // the game puts a character of its own in front
    text.erase(0, text.find_first_not_of(' '));
    return take_command_from_chat(slot, text);
}

// ---- chat ----

void __cdecl on_say(const char* text, const std::int32_t* entity, int to_team) {
    const int slot = *entity;  // an entity starts with its number, which for players is the slot
    if (slot < 0 || slot >= engine::max_clients() || events.size() >= max_events) return;
    if (!engine::is_person(engine::client(slot))) return;
    auto line = one_line(text);
    line.erase(0, line.find_first_not_of(' '));
    if (take_command_from_chat(slot, line)) return;
    if (!line.empty()) events.push_back("! " + std::to_string(engine::connection_id(engine::client(slot))) + (to_team ? " team " : " all ") + line);
}

// Game log from a position on; -1 for wherever it ends now. Text: the position to ask for next.
reply read_log(const request& r) {
    const std::string& from = r.arg;
    constexpr long long max_read = 256 * 1024;
    const std::string mod = engine::dvar_text("fs_game");
    const std::string home = engine::dvar_text(engine::home_path_dvar), name = separator + std::string(engine::dvar_text("g_log")), path = home + separator + engine::log_folder + name;
    std::FILE* file = mod.empty() ? nullptr : std::fopen((home + separator + mod + name).c_str(), "rb");
    if (!file) file = std::fopen(path.c_str(), "rb");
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
