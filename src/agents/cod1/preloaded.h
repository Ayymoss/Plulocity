// The agent for Call of Duty and United Offensive, which the server loads before anything else (LD_PRELOAD).
#pragma once
#define NOT_PLUTONIUM
#include "challenges.h"
#include "console.h"
#include "downloads.h"
#include "own_host.h"
#include "past_proxy.h"
#include "quit.h"
#include "script_runs.h"
#include "scripts.h"
#include "startup.h"

namespace console {
char buffer[2032];
void flush(char* text) { output += text; }
void begin() { engine::call(engine::address::begin_redirect, buffer, static_cast<int>(sizeof buffer), &flush); }
void execute(const char* command) { engine::call(engine::address::execute, command); }
void end() { engine::call(engine::address::end_redirect); }
}  // namespace console

namespace {

void say(const char* message) { reinterpret_cast<void (*)(const char*, ...)>(engine::address::printed)("%s\n", message); }
struct logging final : pluto::logging {
    void info(const char* message) override { say(message); }
    void warn(const char* message) override { say(message); }
    void error(const char* message) override { say(message); }
};

// Those that game scripts can call, by name. The engine asks for each while it reads the scripts.
std::map<std::string, void (*)()> script_functions;
std::map<std::string, void (*)(pluto::entref)> script_methods;
struct scripts final : pluto::gsc {
    void add_method(const char* name, void (*callback)(pluto::entref)) override { script_methods[name] = callback; }
    void add_function(const char* name, void (*callback)()) override { script_functions[name] = callback; }
};
using find_script = void* (*)(const char** name, int* developer);
find_script function_before, method_before;
void* find_function(const char** name, int* developer) {
    const auto found = script_functions.find(*name);
    return found != script_functions.end() ? reinterpret_cast<void*>(found->second) : function_before(name, developer);
}
void* find_method(const char** name, int* developer) {
    const auto found = script_methods.find(*name);
    return found != script_methods.end() ? reinterpret_cast<void*>(found->second) : method_before(name, developer);
}

own_host<logging, scripts> server;
bool is_ready;
bool is_all_in_place = true;  // of what is looked for before anything of this agent is set up

// Another add-on may be there already, and is called after us.
template <typename T> bool step_in(std::uint32_t call, T& before, T ours) {
    before = reinterpret_cast<T>(call + 5 + memory<std::int32_t>(call + 1));
    return redirect_call(call, reinterpret_cast<std::uintptr_t>(before), reinterpret_cast<const void*>(ours));
}

// ---- who players are ----
//
// The server asks the game's makers whose key a player has, by their address, and not at all for one on its own network.
// It only knows the proxy's. That puts the player's own first behind "getchallenge", where servers otherwise ignore it. What
// may come after that is from the player, and not to be believed.

bool own_address(engine::netadr from, engine::netadr& to) {
    unsigned parts[4], port;
    to = from;
    return engine::argc() > 1 && is_proxy_address(from.ip) && !strcasecmp(engine::argv(0), "getchallenge") &&
           std::sscanf(engine::argv(1), "%3u.%3u.%3u.%3u:%5u", &parts[0], &parts[1], &parts[2], &parts[3], &port) == 5 && (parts[0] | parts[1] | parts[2] | parts[3]) < 256 &&
           (std::copy(parts, parts + 4, to.ip), true);
}
engine::netadr asking;  // while a login begins: where they really are. Type 0 otherwise, when the last command is whatever a player has typed
engine::netadr real_one(engine::netadr from) {
    if (asking.type) return asking;
    if (is_ready && is_proxy_address(from.ip)) find_real_ip(from, from.ip);
    return from;
}
int is_lan(engine::netadr from) { return engine::call<int>(engine::address::is_lan_address, real_one(from)); }
void ask_about(engine::netadr from, int challenge) { engine::call(engine::address::authorize, real_one(from), challenge); }

// Only players from the proxy may log in.
using answer_login = void (*)(engine::netadr from);
answer_login challenge_before, connect_before;
void answer_if_from_proxy(answer_login before, const engine::netadr& from) {
    if (is_ready && from.type == 4 && is_past_proxy(from.ip)) reinterpret_cast<void (*)(int, engine::netadr, const char*, ...)>(engine::address::print_out_of_band)(1, from, "%s", past_proxy_text);
    else before(from);
}
void on_challenge(engine::netadr from) {
    engine::netadr own;
    const bool known = own_address(from, own);
    if (known) forget_others(from, own.ip);
    asking = own;
    answer_if_from_proxy(challenge_before, from);
    asking = {};
    if (known) remember_asker(from, own.ip);
}
void on_connect(engine::netadr from) { answer_if_from_proxy(connect_before, from); }

// ---- what the engine calls instead of its own ----

void before_frame(int milliseconds) {
    if (each_frame) each_frame();
    engine::call(engine::address::frame, milliseconds);
}

// For every map. The first is loaded before there are any frames, and its scripts already use what is offered here.
void* on_load(const char* name, char* path, void** entry, void* calls) {
    static bool started;
    if (!started) {
        started = true;
        is_ready = start(&server);
        if (is_ready) {
            needs(is_all_in_place, "calls in the server");
            offer_downloads();
            offer_console();
            offer_log();
            offer_scripts();
            engine::on_scripts_load = load_given_scripts;
            engine::on_mode_start = start_given_scripts;
            find_init = engine::find_init;
            run_init = engine::run_init;
            offer_quiet_quit(engine::address::quit_call, engine::address::goodbye_call);
        }
    }
    void* const loaded = engine::call<void*>(engine::address::load, name, path, entry, calls);
    if (is_ready && loaded) needs(engine::enter_library(loaded), "the game library", "plulocity: this game library is not the one the agent knows. Nobody gets its log or chat");
    if (is_ready && loaded) needs(engine::hook_script_runs(loaded), "scripts that run with a map");
    return loaded;
}

int on_typed(void* game, int what, int slot) {
    if (is_ready && (is_repeated(slot) || take_command_from_say(slot) || take_typed(slot))) return 0;
    return engine::call<int>(engine::address::call_game, game, what, slot);
}

const char* settings_for_clients(int kind) { return engine::with_mod_named(engine::call<const char*>(engine::address::settings_text, kind)); }

__attribute__((constructor)) void step_in_everywhere() {
    unsetenv("LD_PRELOAD");  // this is for the server alone
    if (!engine::is_supported()) { std::fprintf(stderr, "plulocity: this is not the server the agent is for\n"); return; }
    using namespace engine::address;
    bool all = redirect_call(frame_call, frame, reinterpret_cast<const void*>(&before_frame)) & redirect_call(load_call, load, reinterpret_cast<const void*>(&on_load)) &
               redirect_call(typed_call, call_game, reinterpret_cast<const void*>(&on_typed)) & step_in(script_function_call, function_before, &find_function) & step_in(script_method_call, method_before, &find_method);
    if (!step_in(challenge_call, challenge_before, &on_challenge) || !step_in(connect_call, connect_before, &on_connect)) {
        if (!env("PLULOCITY_PROXY").empty()) stop_server("could not hook the logins");  // without one it is a server like any other
        all = false;
    }
    for (const auto call : lan_calls) all &= redirect_call(call, is_lan_address, reinterpret_cast<const void*>(&is_lan));
    for (const auto call : authorize_calls) all &= redirect_call(call, engine::address::authorize, reinterpret_cast<const void*>(&ask_about));
    for (const auto call : settings_calls) all &= redirect_call(call, settings_text, reinterpret_cast<const void*>(&settings_for_clients));
    is_all_in_place = all;
    if (!all) std::fprintf(stderr, "plulocity: not everything in this server is where it should be\n");
}

}  // namespace
