// Messages between game scripts and proxy plugins.
//   [player] plulocity_send(channel, text)     returns 1, or 0 if it could not be sent
//   [player] plulocity_receive(channel)        returns the next text, or undefined
//
// Messages wait until a script asks for them, so none are missed while someone is loading.
#pragma once
#include "visits.h"

namespace {

constexpr int whole_server = 64;  // after the player slots
constexpr std::size_t max_waiting = 1024;
constexpr int max_unread = 64;  // per channel
struct script_message { std::string channel, text; };
std::deque<script_message> for_scripts[whole_server + 1];

bool valid_channel(const std::string& name) {
    return !name.empty() && name.size() <= 32 && name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") == std::string::npos;
}

// One line, but with the characters that are there to separate parts of a text from each other.
std::string script_text(std::string text) {
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < 0x1C) ch = ' ';
    return text.substr(0, max_line);
}

void script_send(int slot) {
    const char* channel = engine::script_argument(0);
    const char* text = engine::script_argument(1);
    const bool sent = valid_channel(channel);
    if (sent) {
        look_who_is_on(true);  // nobody is spoken of before they are on
        wire::writer w;
        std::lock_guard guard(visits_lock);
        w.number(1, slot == whole_server ? 0 : visits[slot].number).text(2, channel).text(3, script_text(text)).either_sign(4, slot == whole_server ? 0 : engine::connection_id(engine::client(slot)));
        event_numbers.add("script", w.out);
    }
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

reply deliver_to_scripts(int slot, const std::string& channel, const std::string& text) {
    if (!valid_channel(channel)) return fail("bad channel");
    if (text.size() > max_line) return fail("too long");
    auto& waiting = for_scripts[slot];
    // Per channel, so that one nobody reads does not hold up the rest.
    const auto unread = std::count_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (unread >= max_unread || waiting.size() >= max_waiting) return fail("no script is reading its messages");
    waiting.push_back({channel, script_text(text)});
    return {true, "", {}};
}

// "<connection id, or - for the whole server>,<channel>", with the text as payload.
reply script_deliver(const request& r) {
    const auto comma = r.arg.find(',');
    if (comma == std::string::npos) return fail("bad channel");
    int slot = whole_server;
    if (r.arg.substr(0, comma) != "-") {
        auto* c = find_client(r.arg.substr(0, comma), engine::cs_connected);
        if (!c) return fail("no such client");
        slot = engine::slot_of(c);
    }
    return deliver_to_scripts(slot, r.arg.substr(comma + 1), std::string(r.payload.begin(), r.payload.end()));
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
