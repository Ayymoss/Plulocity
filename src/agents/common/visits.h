// Who is on, told as it happens: a join before the first line of the log about them, and a leave after the last.
#pragma once
#include "handover.h"
#include "proxy_link.h"
#include "log_hook.h"
#include "players.h"

namespace {

enum class arrival_kind : std::uint64_t { ordinary = 0, moved = 1, rescued = 2 };
enum class reason : std::uint64_t { quit = 0, timed_out = 1, kicked = 2, left_for_another = 3, never_arrived = 4 };

struct visit {
    std::uint64_t number = 0;  // 0 if there is nobody
    std::int64_t client;
    std::string id, address;
    bool bot;
    int login, last_packet;
    std::uint32_t heard;       // when last_packet changed
    std::string name;
};
visit visits[64];
std::recursive_mutex visits_lock;     // one of the games logs from more than one thread
std::uint64_t visit_count;
std::map<int, reason> known_reasons;  // by slot, set by whoever makes someone leave. Under the lock
const request* being_imported;

// Also different from those before a restart, which are lower, and from those of a server that started in the same second.
std::uint64_t new_visit() {
    static const std::uint64_t ours = static_cast<std::uint64_t>(started_at & 0x1FFFFFFF) << 34 | static_cast<std::uint64_t>(std::random_device()() & 0x3FF) << 24;
    return ours | (++visit_count & 0xFFFFFF);
}

// A slot by the number of the visit, or -1.
int slot_of_visit(std::uint64_t number) {
    std::lock_guard guard(visits_lock);
    for (int i = 0; number && i < std::min(engine::max_clients(), 64); ++i) if (visits[i].number == number) return i;
    return -1;
}

void end_visit(int slot) {
    constexpr std::uint32_t quiet = 8000;  // someone who quits says so
    auto& v = visits[slot];
    const auto known = known_reasons.find(slot);
    const auto why = known != known_reasons.end() ? known->second : in_command ? reason::kicked : !v.bot && milliseconds() - v.heard > quiet ? reason::timed_out : reason::quit;
    wire::writer w;
    w.number(1, v.number).text(2, v.id).number(3, slot).number(4, static_cast<std::uint64_t>(why));
    event_numbers.add("player.left", w.out);
    v = {};
    known_reasons.erase(slot);
}

// By a plugin or an admin tool.
reply kick_client(std::uint8_t* c, std::string_view why) {
    { std::lock_guard guard(visits_lock); known_reasons[engine::slot_of(c)] = reason::kicked; }
    engine::drop_client(c, plain(why).c_str());
    return {true, "", {}};
}

reply kick(const request& r) {
    auto* c = find_client(r.arg, engine::cs_connected);
    return c ? kick_client(c, said(r.payload)) : no_such_client();
}

void tell_address(int slot) {
    auto& v = visits[slot];
    if (!v.number || !real_address[slot][0] || v.address == real_address[slot]) return;
    v.address = real_address[slot];
    wire::writer w;
    w.number(1, v.number).text(2, v.address);
    event_numbers.add("player.address", w.out);
}

// Some games let people change theirs while they play, and no log tells.
bool tell_name(int slot, const std::uint8_t* c) {
    auto& v = visits[slot];
    const auto* const name = reinterpret_cast<const char*>(c + engine::cl::name);
    if (v.name == name) return false;
    v.name = name;
    wire::writer w;
    w.number(1, v.number).text(2, wire::utf8(one_line(name)));
    event_numbers.add("player.renamed", w.out);
    return true;
}

void begin_visit(int slot, std::uint8_t* c, const std::string& id, bool bot) {
    auto& v = visits[slot];
    v = {new_visit(), engine::connection_id(c), id, real_address[slot], bot, engine::field<int>(c, engine::cl::last_connect_time), engine::field<int>(c, engine::cl::last_packet_time), milliseconds(), reinterpret_cast<const char*>(c + engine::cl::name)};
    known_reasons.erase(slot);
    const auto how = !being_imported ? arrival_kind::ordinary : being_imported->arg == "-" ? arrival_kind::moved : arrival_kind::rescued;
    wire::writer w;
    w.number(1, v.number).text(2, id).text(3, wire::utf8(one_line(reinterpret_cast<const char*>(c + engine::cl::name)))).number(4, slot).number(5, bot).number(6, static_cast<std::uint64_t>(how))
        .text(7, being_imported ? being_imported->origin : "").text(8, v.address);
    event_numbers.add("player.joined", w.out);
}

// Compares who is on with who was. While a line is logged, those who are gone can still have more to say.
bool look_who_is_on(bool logging) {
    std::lock_guard guard(visits_lock);
    if (!engine::running()) return false;
    bool changed = false;
    for (int i = 0; i < std::min(engine::max_clients(), 64); ++i) {
        auto* c = engine::client(i);
        auto& v = visits[i];
        const bool there = engine::field<int>(c, engine::cl::state) >= engine::cs_connected, bot = there && engine::is_bot(c);
        const auto id = there && !bot ? engine::player_id(c) : std::string();
        const bool here = there && id != "-";  // in CoD4x, Steam has yet to say who they are
        const bool same = here && v.number && v.bot == bot && v.client == engine::connection_id(c) && (bot || (v.id == id && v.login == engine::field<int>(c, engine::cl::last_connect_time)));
        if (same) {
            if (const int packet = engine::field<int>(c, engine::cl::last_packet_time); packet != v.last_packet) { v.last_packet = packet; v.heard = milliseconds(); }
            tell_address(i);
            changed |= tell_name(i, c);
            continue;
        }
        if (v.number && (here || !logging)) { end_visit(i); changed = true; }
        if (here) { begin_visit(i, c, id, bot); changed = true; }
    }
    return changed;
}

// Whoever is gone after a console command, and not told of yet, was sent away by it.
void blame_command() {
    std::lock_guard guard(visits_lock);
    if (!engine::running()) return;
    for (int i = 0; i < std::min(engine::max_clients(), 64); ++i)
        if (visits[i].number && engine::field<int>(engine::client(i), engine::cl::state) < engine::cs_connected) known_reasons.emplace(i, reason::kicked);
}

// ---- the game's log ----

// As the engine puts it before what it is told to log.
std::string log_time() {
    char text[32];
    const int seconds = engine::log_time() / 1000;
    if (engine::log_has_real_time()) std::snprintf(text, sizeof text, "%lld ", static_cast<long long>(std::time(nullptr)));
    else std::snprintf(text, sizeof text, "%3i:%i%i ", seconds / 60, seconds % 60 / 10, seconds % 10);
    return text;
}

// Not always a whole line.
void on_log(const char* text) {
    constexpr std::size_t engine_limit = 1023, longest = 64 * 1024;
    static std::string unfinished;
    std::lock_guard guard(visits_lock);
    look_who_is_on(true);
    const auto all = (log_time() + text).substr(0, engine_limit);
    for (std::size_t from = 0; from < all.size();) {
        const auto end = all.find('\n', from);
        unfinished += all.substr(from, end == std::string::npos ? end : end - from);
        from = end == std::string::npos ? all.size() : end + 1;
        if (end == std::string::npos && unfinished.size() < longest) continue;
        if (!unfinished.empty() && unfinished.back() == '\r') unfinished.pop_back();
        wire::writer w;
        event_numbers.add("log", w.text(1, unfinished).out);
        unfinished.clear();
    }
}

void offer_log() {
    needs(engine::hook_log(on_log), "the game's log", "plulocity: could not hook the game's log, so nobody gets it");
}

// ---- state ----

// Something short that is the same on servers whose players may use the same files, such as "any". Empty in games where it does not matter.
std::string (*allowed_files)() = [] { return std::string(); };

bool checks_tickets;  // see ticket_check.h

std::string describe() {
    wire::writer w;
    int free = 0;
    for (int i = 0; i < engine::max_clients(); ++i) free += is_open(i);
    w.text(1, engine::map_name()).text(2, engine::gametype()).number(3, engine::max_clients()).text(4, wire::utf8(engine::dvar_text("sv_hostname"))).number(6, match_number).number(7, match_over).number(8, free);
    if (const auto more = more_about_level(); !more.empty()) w.text(10, more.substr(more[0] == ' '));
    w.number(19, std::max(round_now(), 0)).number(20, checks_tickets);
    for (const char* name : {"gamename", "version", "shortversion", "fs_game", "fs_basepath", "fs_homepath", "sv_running", "g_log", "logfile", "_website"})
        if (const std::string value = engine::dvar_text(name); !value.empty()) { wire::writer pair; w.message(12, pair.text(1, name).text(2, wire::utf8(value)).out); }
    if (const auto files = allowed_files(); !files.empty()) { wire::writer pair; w.message(12, pair.text(1, "plulocity_files").text(2, files).out); }
    std::lock_guard guard(visits_lock);
    for (int i = 0; i < std::min(engine::max_clients(), 64); ++i) {
        auto* c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) < engine::cs_connected) continue;
        const bool bot = engine::is_bot(c);
        const auto id = bot ? std::string() : engine::player_id(c);
        const int ping = engine::field<int>(c, engine::cl::ping);  // none has been measured until the first exchanges are done
        wire::writer p;
        p.number(1, visits[i].number).text(2, id == "-" ? "" : id).text(3, wire::utf8(one_line(reinterpret_cast<const char*>(c + engine::cl::name)))).number(4, i).number(5, bot).number(6, ping < 0 || ping > 999 ? 0 : ping)
            .number(7, static_cast<std::uint64_t>(static_cast<std::int64_t>(engine::score(i)))).text(8, real_address[i]).number(9, arrivals[i].pending).number(10, synthetic[i]).either_sign(11, engine::connection_id(c)).number(12, !bot && (confirmed[i] || is_known_for_certain(c))).number(13, muted[i]);
        w.message(5, p.out);
    }
    return w.out;
}

// What nobody needs to wait for the next regular one to learn.
std::string outline() {
    std::string text = std::string(engine::map_name()) + " " + engine::gametype() + " " + std::to_string(match_number) + (match_over ? " over" : "") + " " + std::to_string(round_now());
    for (int i = 0; i < engine::max_clients(); ++i) text += is_open(i) ? '-' : arrivals[i].pending ? '>' : muted[i] ? '/' : real_address[i][0] ? '+' : '.';
    return text;
}

void follow_visits() {
    constexpr std::uint32_t regularly = 2000, at_most = 50;
    static std::uint32_t last;
    static std::string before;
    static bool changed;
    changed |= look_who_is_on(false);
    const auto now = milliseconds();
    if (now - last < at_most) return;
    auto outlined = outline();
    if (!changed && outlined == before && now - last < regularly) return;
    changed = false;
    before = std::move(outlined);
    last = now;
    set_state(describe());
}

// ---- those who come and go by our own doing ----

reply take_in(const request& r) {
    std::lock_guard guard(visits_lock);
    being_imported = &r;
    auto out = import_client(r);
    if (out.ok) {
        // Their slot gets its time of login only after the game has logged that they joined.
        for (int i = 0; i < std::min(engine::max_clients(), 64); ++i)
            if (arrivals[i].pending && visits[i].number && visits[i].client == engine::connection_id(engine::client(i))) visits[i].login = engine::field<int>(engine::client(i), engine::cl::last_connect_time);
        look_who_is_on(true);
    }
    being_imported = nullptr;
    return out;
}

void offer_visits() {
    requests["import"] = take_in;
    requests["kick"] = kick;
    on_let_go = [](int slot, bool arrived) { std::lock_guard guard(visits_lock); known_reasons[slot] = arrived ? reason::left_for_another : reason::never_arrived; };
}

}  // namespace
