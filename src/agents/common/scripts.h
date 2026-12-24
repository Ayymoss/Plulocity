// Messages between game scripts and proxy plugins.
//   [player] plulocity_send(channel, text)     returns 1, or 0 if it could not be sent
//   [player] plulocity_receive(channel)        returns the next text, or undefined
//
// Messages wait until a script asks for them, so none are missed while someone is loading.
#pragma once
#include "common.h"

namespace {

constexpr int whole_server = 64;  // after the player slots
constexpr std::size_t max_waiting = 1024, max_script_text = 1000;
constexpr int max_unread = 64;  // per channel
struct script_message { std::string channel, text; };
std::deque<script_message> for_scripts[whole_server + 1];

bool valid_channel(const std::string& name) {
    return !name.empty() && name.size() <= 32 && name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") == std::string::npos;
}

std::string one_line(std::string text) {
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    return text.substr(0, max_script_text);
}

void script_send(int slot) {
    const char* channel = engine::script_argument(0);
    const char* text = engine::script_argument(1);
    const bool sent = valid_channel(channel) && events.size() < max_events;
    if (sent) events.push_back("@ " + (slot == whole_server ? "-" : std::to_string(engine::chan(engine::client(slot)).qport)) + " " + channel + " " + one_line(text));
    engine::script_return(sent ? 1 : 0);
}

void script_receive(int slot) {
    const char* channel = engine::script_argument(0);
    auto& waiting = for_scripts[slot];
    const auto found = std::find_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (found == waiting.end()) return;  // no result is undefined
    engine::script_return(found->text.c_str());
    waiting.erase(found);
}

bool is_player(pluto::entref who) { return who.kind == 0 && who.number < engine::max_clients(); }
void __cdecl script_send_function() { script_send(whole_server); }
void __cdecl script_receive_function() { script_receive(whole_server); }
void __cdecl script_send_method(pluto::entref who) { if (is_player(who)) script_send(who.number); }
void __cdecl script_receive_method(pluto::entref who) { if (is_player(who)) script_receive(who.number); }

// "<connection id, or - for the whole server>,<channel>", with the text as payload.
reply script_deliver(const request& r) {
    const auto& [command, to, payload] = r;
    const auto comma = to.find(',');
    if (comma == std::string::npos || !valid_channel(to.substr(comma + 1))) return fail("bad channel");
    if (payload.size() > max_script_text) return fail("too long");
    int slot = whole_server;
    if (to.substr(0, comma) != "-") {
        auto* c = find_client(to.substr(0, comma), engine::cs_connected);
        if (!c) return fail("no such client");
        slot = engine::slot_of(c);
    }
    const auto channel = to.substr(comma + 1);
    auto& waiting = for_scripts[slot];
    // Per channel, so that one nobody reads does not hold up the rest.
    const auto unread = std::count_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (unread >= max_unread || waiting.size() >= max_waiting) return fail("no script is reading its messages");
    waiting.push_back({channel, one_line(std::string(payload.begin(), payload.end()))});
    return {true, "", {}};
}

void offer_scripts() {
    requests["script"] = script_deliver;
    on_vacant.push_back([](int slot) { for_scripts[slot].clear(); });
    host->gsc()->add_function("plulocity_send", script_send_function);
    host->gsc()->add_function("plulocity_receive", script_receive_function);
    host->gsc()->add_method("plulocity_send", script_send_method);
    host->gsc()->add_method("plulocity_receive", script_receive_method);
}

}  // namespace
