// Messages between game scripts and proxy plugins.
//   [player] plulocity_send(channel, text)     returns 1, or 0 if it could not be sent
//   [player] plulocity_receive(channel)        returns the next text, or undefined
//   [player] plulocity_answer(channel, text)   answers the question last received there: 1, or 0 if nobody waits for that
//
// Messages wait until a script asks for them, so none are missed while someone is loading. A script only knows the channel of
// what it answers. So there is one question at a time on each: the next is held back until the last is answered, but not for ever.
// An answer that comes later than that is taken for one to the next question.
#pragma once
#include "visits.h"

namespace {

constexpr int whole_server = 64;  // after the player slots
constexpr std::size_t max_waiting = 1024;
constexpr int max_unread = 64;  // per channel
constexpr std::uint32_t answers_may_be_late = 10000;  // for so long after nobody waits any more, the next is still held back
struct script_question { std::uint64_t number; std::uint32_t until; int collected_in; };  // number 0 for what is none. In which map, by the server's id for it
struct script_message { std::string channel, text; script_question asks; };
std::deque<script_message> for_scripts[whole_server + 1];
std::map<std::string, script_question> to_answer[whole_server + 1];  // by channel

bool is_past(std::uint32_t when) { return static_cast<std::int32_t>(milliseconds() - when) >= 0; }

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

// Nobody waits for them any more, so they are not to take the place of others.
void forget_old_questions(std::deque<script_message>& waiting) {
    std::erase_if(waiting, [](const auto& m) { return m.asks.number && is_past(m.asks.until); });
}

void script_receive(int slot) {
    const char* channel = engine::script_argument(0);
    auto& waiting = for_scripts[slot];
    forget_old_questions(waiting);
    const auto found = std::find_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (found == waiting.end()) return;  // no result is undefined
    if (found->asks.number) {
        auto& open = to_answer[slot];
        if (const auto last = open.find(found->channel); last != open.end() && !is_past(last->second.until + answers_may_be_late)) return;
        found->asks.collected_in = engine::server_id();
        open[found->channel] = found->asks;
    }
    engine::script_return(found->text.c_str());
    waiting.erase(found);
}

void script_answer(int slot) {
    auto& open = to_answer[slot];
    const auto found = open.find(engine::script_argument(0));
    const bool wanted = found != open.end() && !is_past(found->second.until);
    if (wanted) tell_proxy("proxy.answer", wire::writer().number(1, found->second.number).text(2, script_text(engine::script_argument(1))).out);
    if (found != open.end()) open.erase(found);
    engine::script_return(wanted ? 1 : 0);
}

bool is_player(pluto::entref who) { return who.kind == 0 && who.number < engine::max_clients(); }
void __cdecl script_send_function() { script_send(whole_server); }
void __cdecl script_receive_function() { script_receive(whole_server); }
void __cdecl script_answer_function() { script_answer(whole_server); }
void __cdecl script_send_method(pluto::entref who) { if (is_player(who)) script_send(who.number); }
void __cdecl script_receive_method(pluto::entref who) { if (is_player(who)) script_receive(who.number); }
void __cdecl script_answer_method(pluto::entref who) { if (is_player(who)) script_answer(who.number); }

// "<connection id, or - for the whole server>", with the number of a question as payload that nobody wants an answer to any more.
// If a script has it already, that may still answer, and is given as long as for one that is late.
reply script_forget(const request& r) {
    const auto number = std::strtoull(std::string(r.payload.begin(), r.payload.end()).c_str(), nullptr, 10);
    int slot = whole_server;
    if (r.arg != "-") {
        auto* c = find_client(r.arg, engine::cs_connected);
        if (!c) return no_such_client();
        slot = engine::slot_of(c);
    }
    std::erase_if(for_scripts[slot], [&](const auto& m) { return m.asks.number && m.asks.number == number; });
    for (auto& [channel, asks] : to_answer[slot]) if (asks.number == number && !is_past(asks.until)) asks.until = milliseconds();
    return {true, "", {}};
}

reply deliver_to_scripts(int slot, const std::string& channel, const std::string& text, script_question asks = {}) {
    if (!valid_channel(channel)) return fail("bad channel");
    if (text.size() > max_line) return fail("too long");
    auto& waiting = for_scripts[slot];
    forget_old_questions(waiting);
    // Per channel, so that one nobody reads does not hold up the rest.
    const auto unread = std::count_if(waiting.begin(), waiting.end(), [&](const auto& m) { return m.channel == channel; });
    if (unread >= max_unread || waiting.size() >= max_waiting) return fail("no script is reading its messages");
    waiting.push_back({channel, script_text(text), asks});
    return {true, "", {}};
}

// "<connection id, or - for the whole server>,<channel>", with the text as payload. If it is a question, then also
// ",<number>,<for how many milliseconds somebody waits>".
reply script_deliver(const request& r) {
    const auto comma = r.arg.find(',');
    if (comma == std::string::npos) return fail("bad channel");
    std::string channel = r.arg.substr(comma + 1);
    script_question asks{};
    if (const auto end = channel.find(','); end != std::string::npos) {
        char* rest = nullptr;
        asks.number = std::strtoull(channel.c_str() + end + 1, &rest, 10);
        if (!asks.number || *rest != ',') return fail("bad question");
        asks.until = milliseconds() + static_cast<std::uint32_t>(std::strtoul(rest + 1, nullptr, 10));
        channel.resize(end);
    }
    int slot = whole_server;
    if (r.arg.substr(0, comma) != "-") {
        auto* c = find_client(r.arg.substr(0, comma), engine::cs_connected);
        if (!c) return no_such_client();
        slot = engine::slot_of(c);
    }
    return deliver_to_scripts(slot, channel, std::string(r.payload.begin(), r.payload.end()), asks);
}

void offer_scripts() {
    requests["script"] = script_deliver;
    requests["script.forget"] = script_forget;
    // Whatever was to answer is gone, but for what the new scripts have collected already, as they start before the first frame.
    // What nobody has collected yet is for them too.
    on_scripts_anew.push_back([] { for (auto& open : to_answer) std::erase_if(open, [](const auto& asked) { return asked.second.collected_in != engine::server_id(); }); });
    on_vacant.push_back([](int slot) { for_scripts[slot].clear(); to_answer[slot].clear(); });
    host->gsc()->add_function("plulocity_send", script_send_function);
    host->gsc()->add_function("plulocity_receive", script_receive_function);
    host->gsc()->add_function("plulocity_answer", script_answer_function);
    host->gsc()->add_method("plulocity_send", script_send_method);
    host->gsc()->add_method("plulocity_receive", script_receive_method);
    host->gsc()->add_method("plulocity_answer", script_answer_method);
}

}  // namespace
