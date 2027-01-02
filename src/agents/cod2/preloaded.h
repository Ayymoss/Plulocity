// The agent for Call of Duty 2, which the server loads along with its add-on (LD_PRELOAD).
#pragma once
#define NOT_PLUTONIUM
#include "challenges.h"
#include "console.h"
#include "downloads.h"
#include "own_host.h"
#include "past_proxy.h"
#include "rejoin.h"  // see allowed_files
#include "quit.h"
#include "script_runs.h"
#include "scripts.h"
#include "startup.h"

namespace console {
char buffer[2032];
void flush(char* text) { output += text; }
void begin() { engine::function<void(char*, int, void (*)(char*))>(0x8060BA2)(buffer, sizeof buffer, &flush); }
void execute(const char* command) { engine::function<void(const char*)>(0x80608A6)(command); }
void end() { engine::function<void()>(0x8060BDC)(); }
}  // namespace console

namespace {

void say(const char* message) { engine::function<void(const char*, ...)>(engine::address::print)("%s\n", message); }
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
engine::find_script function_before, method_before;
template <typename Known> void* find(const Known& known, engine::find_script before, const char** name, int* developer) {
    const auto found = known.find(*name);
    if (found == known.end()) return before(name, developer);
    *developer = 0;
    return reinterpret_cast<void*>(found->second);
}
void* find_function(const char** name, int* developer) { return find(script_functions, function_before, name, developer); }
void* find_method(const char** name, int* developer) { return find(script_methods, method_before, name, developer); }

own_host<logging, scripts> server;

void on_typed(int slot) { if (!is_repeated(slot) && !take_command_from_say(slot) && !take_typed(slot)) engine::act_on_typed(slot); }

// zk_libcod keeps where each player really is, for status, scripts and its own bans, but only knows the proxy's address.
void tell_addresses() {
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* const extra = engine::libcod::player(i);
        if (!extra) return;
        engine::netadr real{4, {}, 0, {}};
        int parts[4], port;
        if (engine::field<int>(engine::client(i), engine::cl::state) < engine::cs_connected || std::sscanf(real_address[i], "%d.%d.%d.%d:%d", &parts[0], &parts[1], &parts[2], &parts[3], &port) != 5) continue;
        std::copy(parts, parts + 4, real.ip);
        real.port = htons(static_cast<std::uint16_t>(port));
        std::memcpy(extra + engine::libcod::real_address, &real, sizeof real);
    }
}
void frame() {
    if (each_frame) each_frame();
    tell_addresses();
}

// With sv_pure, clients only open files that are on a list from their server. If they are moved to one with another list, they stop
// with "impure client": on the way there, as they show the picture of the next map while the last list still holds, or that
// server throws them out. So the proxy has them leave and join again, which has them start over with their files.
std::string files_of_pure_server() {
    std::uint64_t sum = 0xCBF29CE484222325;  // FNV-1a
    const std::string list = engine::dvar_text("sv_iwds");
    for (const unsigned char ch : list) sum = (sum ^ ch) * 0x100000001B3;
    char text[17];
    std::snprintf(text, sizeof text, "%016llx", static_cast<unsigned long long>(sum));
    return list.empty() ? "any" : text;
}

// When the game begins, and before it loads its first map.
void begin() {
    if (!start(&server)) return;
    offer_downloads();
    offer_console();
    offer_log();
    offer_rejoin();
    allowed_files = files_of_pure_server;
    engine::explain_impure();
    offer_scripts();
    engine::on_scripts_load = load_given_scripts;
    engine::on_mode_start = start_given_scripts;
    find_init = engine::find_init;
    run_init = engine::run_init;
    needs(engine::hook_script_runs(), "scripts that run with a map");
    offer_quiet_quit(engine::address::quit_call, engine::address::goodbye_call);
    function_before = engine::take_script_call(engine::address::script_function_call, &find_function);
    method_before = engine::take_script_call(engine::address::script_method_call, &find_method);
    needs(function_before && method_before, "script functions", "plulocity: scripts cannot reach plugins");
    needs(engine::hook_commands(on_typed), "typed commands", "plulocity: players cannot type proxy commands");
    engine::find_real = find_real_ip;
    engine::before_login = forget_others;
    engine::after_login = remember_asker;
    if (!needs(engine::hook_authorization([](const engine::netadr& from) { return is_proxy_address(from.ip); }, [](const engine::netadr& from) { return is_past_proxy(from.ip); }, past_proxy_text), "logins")) stop_server("could not hook the logins");
    needs(engine::name_mods(), "the name of the mod", "plulocity: players who come from a server with a mod may keep it here");
    needs(engine::lift_limits(), "zk_libcod's limits", "plulocity: this version of zk_libcod will let only a few players log in at a time");
    // Without frames, nothing else says it.
    if (!needs(engine::hook_frames(frame), "the server's frames", "plulocity: this server is not one the agent can work in")) say_self_check();
}

__attribute__((constructor)) void step_in() {
    if (std::strcmp(reinterpret_cast<const char*>(engine::address::change_map_text), "loadingnewmap\n%s\n%s") || !engine::hook_start(begin)) std::fprintf(stderr, "plulocity: this is not the server the agent is for\n");
}

}  // namespace
