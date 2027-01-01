// What an admin tool can have this server do. What concerns players goes by their visit, not by their slot, which may be
// someone else's by then.
//
// Console commands run in their own turn, one for each frame. A game says in its agent.cpp how one is run:
//   begin()          has the game print into output
//   execute(text)    runs it. May never come back, as games jump out of a command that ends the map
//   end()            has the game print where it always does
#pragma once
#include "proxy_link.h"
#include "scripts.h"
#include "settings.h"
#include "visits.h"

namespace console {
inline std::string output;
void begin();
void execute(const char* command);
void end();
}  // namespace console

namespace {

// Set by a game whose commands belong on another thread than its server's, which then calls run_commands itself. Before start() in one of Plutonium's.
bool runs_commands_elsewhere;

// To start again with another agent, see restart.h.
reply (*restart_game)(const connection* asks);

job running;            // the console command, while there is one
bool is_running;
void (*ask_own_server)(job j, std::string command);  // for a game whose output cannot be read otherwise

// Also ends one that the game broke off by jumping out of it.
void finish_command(outcome how, const char* why) {
    if (!is_running) return;
    is_running = false;
    console::end();
    if (runs_commands_elsewhere) blame_command();  // the server's own thread tells of them, in its next frame
    else look_who_is_on(false);  // whoever is gone was sent away by this
    in_command = false;
    answer(running.to, running.request, how, why, console::output, ask_own_server != nullptr);
    running = {};
    console::output.clear();
}

void run_command(const std::string& text) {
    static char command[1024];  // nothing of ours that has to be tidied up may exist if the game jumps out
    std::snprintf(command, sizeof command, "%s", text.c_str());
    console::output.clear();
    is_running = true;
    in_command = true;
    console::begin();
    console::execute(command);
}

// If a value stays one when it is put between quotes. IW4MAdmin's game interface separates parts of one with the last control
// characters, and escapes the quotes in it. The console counts those too, so then nothing may be there that ends a command.
bool can_be_quoted(std::string_view text) {
    bool escaped = false, quotes = false;
    for (const char ch : text) {
        if (static_cast<unsigned char>(ch) < 0x1C || (ch == '"' && !escaped)) return false;
        quotes |= ch == '"';
        escaped = ch == '\\' && !escaped;
    }
    return !escaped && !(quotes && text.find(';') != std::string_view::npos);
}
bool is_name(std::string_view text) {
    return !text.empty() && text.size() < 128 && std::all_of(text.begin(), text.end(), [](unsigned char ch) { return std::isalnum(ch) || ch == '_'; });
}

// On the thread where the game runs commands of its own.
void run_commands() {
    if (is_running) finish_command(broken_off, "the game broke it off, as it does when a map ends");
    if (is_stopping) {
        static bool is_told;  // it may take the game a few frames, or it hangs. Nobody waits for what it prints
        if (!is_told) { is_told = true; console::execute("quit"); }
        return;
    }
    if (!engine::running()) return;
    if (runs_commands_elsewhere && has_to_wait()) return;
    job j;
    if (!next_job(console_jobs, j)) return;
    std::string text, value;
    bool wants_output = false;
    for (wire::reader r(j.body); r.next();) {
        if (r.field == 1) text = r.text;
        if (r.field == 2) { value = r.text; wants_output = r.value; }
    }
    if (j.type == "dvar.set") {
        if (!is_name(text) || !can_be_quoted(value)) return answer(j.to, j.request, failed, "not a name and value that can be set", {});
        text = "set " + text + " \"" + value + "\"";
    }
    if (text.empty() || text.size() > 1000) return answer(j.to, j.request, failed, "a command has 1 to 1000 characters", {});
    if (j.type == "exec" && wants_output && ask_own_server) return ask_own_server(std::move(j), std::move(text));
    running = std::move(j);
    run_command(text);
    finish_command(done, "");
}

// ---- those that need no console ----

struct target { int slot; std::string text, channel; };

// "tell" and "kick" have the text second, and "script.send" third.
target read_target(const std::string& body) {
    target t{-1, {}, {}};
    std::uint64_t number = 0;
    std::vector<std::string> texts;
    for (wire::reader r(body); r.next();) if (r.field == 1) number = r.value; else texts.emplace_back(r.text);
    if (!texts.empty()) t.text = texts.back();
    if (texts.size() > 1) t.channel = texts.front();
    t.slot = number ? slot_of_visit(number) : whole_server;
    return t;
}

// What their game told of its settings, as "\\name\\value\\name\\value". Without what says who they are, which visits tell, and
// without what others could use to pass for them.
std::string settings_of(int slot, std::uint8_t* c) {
    constexpr std::size_t longest_text = 1024, longest_value = 128;
    wire::writer w;
    { std::lock_guard guard(visits_lock); w.number(1, visits[slot].number); }
    if constexpr (engine::cl::userinfo != 0) {
        const auto* const text = reinterpret_cast<const char*>(c + engine::cl::userinfo);
        std::string_view left(text, strnlen(text, longest_text));
        const auto next = [&] {
            const auto end = std::min(left.find('\\'), left.size());
            const auto part = left.substr(0, end);
            left.remove_prefix(std::min(end + 1, left.size()));
            return part;
        };
        if (left.starts_with('\\')) left.remove_prefix(1);
        while (!left.empty()) {
            const auto name = next(), value = next();
            std::string lower(name);
            for (char& ch : lower) ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
            const auto has = [&](const char* part) { return lower.find(part) != std::string::npos; };
            if (!is_name(name) || value.empty() || value.size() > longest_value || lower == "name" || lower == "ip" || lower == "qport") continue;
            if (has("pass") || has("challenge") || has("ticket") || has("token") || has("auth") || has("secret") || has("session") || has("key") || has("guid") || has("xuid") || has("steam") || has("playerid") || has("addr")) continue;
            wire::writer pair;
            w.message(2, pair.text(1, name).text(2, wire::utf8(value)).out);
        }
    }
    return w.out;
}

reply admin_command(const job& j) {
    if (j.type == "say") {
        wire::reader r(j.body);
        const auto text = r.next() && r.field == 1 ? plain(r.text) : "";
        for (int i = 0; i < engine::max_clients(); ++i) {
            auto* c = engine::client(i);
            if (engine::field<int>(c, engine::cl::state) == engine::cs_active && engine::is_person(c)) engine::print(c, text);
        }
        return {true, "", {}};
    }
    if (j.type == "dvar.get") {
        wire::reader r(j.body);
        if (!r.next() || r.field != 1 || !is_name(r.text)) return fail("not a name");
        const std::string value = engine::dvar_text(std::string(r.text).c_str());
        return {true, "", {value.begin(), value.end()}, engine::has_setting ? cause::other : cause::no_such_setting};
    }
    const auto t = read_target(j.body);
    if (t.slot < 0) return fail("they are not on this server any more", cause::not_here);
    auto* const c = t.slot == whole_server ? nullptr : engine::client(t.slot);
    if (j.type == "script.send") return deliver_to_scripts(t.slot, t.channel, t.text);
    if (!c) return fail("it has to say whom");
    if (j.type == "player.settings") {
        const auto out = settings_of(t.slot, c);
        return {true, "", {out.begin(), out.end()}};
    }
    if (j.type == "tell") {
        return tell_client(c, t.text);
    }
    if (j.type == "kick") {
        return kick_client(c, t.text);
    }
    return fail("this server cannot do that");
}

// ---- in every frame ----

bool answer_job(const job& j) {
    reply out = fail("no map running");
    if (is_stopping) out = fail("the server is restarting", cause::loading_map);  // to the proxy it is the same: try again, or another
    else if (engine::running()) {
        if (j.type == "agent.restart") out = restart_game(j.to.get());
        else if (j.type.starts_with("agent.")) {
            request r{j.type.substr(6), "-", {}, j.to->from, {}, 0, {}, false, {}};
            for (wire::reader a(j.body); a.next();) switch (a.field) {
                case 1: r.arg = a.text; break;
                case 2: r.payload.assign(a.text.begin(), a.text.end()); break;
                case 4: r.origin = a.text; break;
                case 5: r.base = a.value; break;
                case 6: r.who = a.text; break;
                case 7: r.is_certain = a.value; break;
                case 8: r.client = static_cast<std::int64_t>(a.value >> 1) ^ -static_cast<std::int64_t>(a.value & 1); break;
            }
            const auto found = requests.find(r.command);
            out = found == requests.end() ? fail("unknown command") : found->second(r);
        }
        else out = admin_command(j);
    }
    if (out.is_later) return false;
    answer(j.to, j.request, out.ok ? done : failed, out.text, {reinterpret_cast<const char*>(out.payload.data()), out.payload.size()}, false, out.what);
    return true;
}


void do_jobs() {
    is_doing_jobs = true;
    if (engine::running()) show_held_texts();
    constexpr int most_admin = 16;  // for each frame, so that a tool in a hurry does not hold up the game
    for (job j; next_job(ticket_jobs, j);) {
        if (answer_job(j)) continue;
        std::lock_guard guard(job_lock);
        ticket_jobs.push_front(std::move(j));
        break;
    }
    for (job j; next_job(handovers, j);) answer_job(j);
    job j;
    for (int i = 0; i < most_admin && next_job(admin_jobs, j); ++i) answer_job(j);
    is_doing_jobs = false;
}

}  // namespace
