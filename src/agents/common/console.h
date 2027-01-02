// What players type: chat and console commands.
#pragma once
#include "proxy_link.h"

namespace {

// ---- commands ----

// Those passed to the proxy. A deque, so their text stays put.
std::deque<std::string> commands;

// With that of its plugin in front if it has to be told from another: "duel:duel".
bool is_command_name(const std::string& name) {
    return !name.empty() && name.size() <= 80 && name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_:") == std::string::npos;
}

void pass_command(int slot, const std::string& line) {
    if (slot >= 0 && slot < engine::max_clients()) tell_proxy("proxy.typed", engine::connection_id(engine::client(slot)), one_line(line).substr(0, 200));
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
    const auto name = line.substr(0, line.find(' '));
    if (!is_command_name(name)) return false;
    pass_command(slot, line);
    // The proxy says so if there is none of that name. But the game still gets it, as a script of the owner's may know it.
    return std::find(commands.begin(), commands.end(), name) != commands.end();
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
    if (slot < 0 || slot >= engine::max_clients()) return;
    if (!engine::is_person(engine::client(slot))) return;
    engine::withholds_chat = muted[slot];
    auto line = one_line(text);
    line.erase(0, line.find_first_not_of(' '));
    if (take_command_from_chat(slot, line)) return;
    if (!line.empty()) tell_proxy("proxy.chat", engine::connection_id(engine::client(slot)), line, to_team != 0, muted[slot]);
}

// "<connection id>", with 1 or 0 as payload.
reply mute(const request& r) {
    if (!engine::can_withhold_chat) return fail("this server cannot mute anyone");
    auto* c = find_client(r.arg, engine::cs_connected);
    if (!c || r.payload.empty()) return no_such_client();
    muted[engine::slot_of(c)] = r.payload[0] == '1';
    return {true, "", {}};
}

// Has a console command passed to the proxy when a player types it.
reply register_command(const request& r) {
    const std::string& name = r.arg;
    if (!is_command_name(name)) return fail("bad command name");
    if (std::find(commands.begin(), commands.end(), name) != commands.end()) return {true, "", {}};
    commands.push_back(name);
    host->commands()->add(commands.back().c_str(), on_player_command);
    return {true, "", {}};
}

void offer_console() {
    requests["register"] = register_command;
    needs(engine::hook_chat(on_say), "chat", "plulocity: plugins will not see all chat");
    requests["mute"] = mute;
    on_vacant.push_back([](int slot) { muted[slot] = false; });
}

}  // namespace
