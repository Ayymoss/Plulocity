// Plulocity agent for Call of Duty 4 with the CoD4x server, as a plugin of that.
#define NOT_PLUTONIUM
#include "console.h"
#include "downloads.h"
#include "own_host.h"
#include "past_proxy.h"
#include "quit.h"
#include "rejoin.h"  // they hang if their mod changes while they stay connected, or if they join from inside a game
#include "script_runs.h"
#include "scripts.h"
#include "startup.h"

namespace console {
extern "C" { void Com_BeginRedirect(char*, int, void (*)(char*, int)); void Com_EndRedirect(); void Cmd_ExecuteSingleCommand(int, int, const char*); }
char buffer[2032];
void flush(char* text, int) { output += text; }
void begin() { Com_BeginRedirect(buffer, sizeof buffer, &flush); }
void execute(const char* command) { Cmd_ExecuteSingleCommand(0, 0, command); }
void end() { Com_EndRedirect(); }
}  // namespace console

namespace {

struct logging final : pluto::logging {
    void info(const char* message) override { Plugin_Printf("%s\n", message); }
    void warn(const char* message) override { Plugin_PrintWarning("%s\n", message); }
    void error(const char* message) override { Plugin_PrintError("%s\n", message); }
};

struct scripts final : pluto::gsc {
    void add_method(const char* name, void (*callback)(pluto::entref)) override { Plugin_ScrAddMethod(name, reinterpret_cast<void (*)(int)>(reinterpret_cast<void*>(callback))); }  // the same four bytes
    void add_function(const char* name, void (*callback)()) override { Plugin_ScrAddFunction(name, callback); }
};

own_host<logging, scripts> server;

void on_typed(int slot) { if (!is_repeated(slot) && !take_command_from_say(slot) && !take_typed(slot)) ClientCommand(slot); }

}  // namespace

#define FROM_SERVER extern "C" __attribute__((visibility("default")))

FROM_SERVER void OnInfoRequest(plugin_info* info) {
    *info = {4, 0, 1, 0, "Plulocity agent", "Lets a Plulocity proxy move players between servers", ""};
}

FROM_SERVER int OnInit() {
    if (!start(&server)) return -1;
    not_now = engine::busy;
    is_known_for_certain = engine::is_confirmed_by_steam;
    offer_downloads();
    offer_console();
    offer_log();
    offer_rejoin();
    has_same_map = engine::has_map;
    offer_scripts();
    engine::on_scripts_load = load_given_scripts;
    engine::on_mode_start = start_given_scripts;
    find_init = engine::find_init;
    run_init = engine::run_init;
    needs(engine::hook_script_runs(), "scripts that run with a map");
    shut_down = engine::address_of(SV_Shutdown);
    goodbye = engine::address_of(SV_FinalMessage);
    without_goodbye = only_return;
    needs(engine::redirect_calls(Com_Quit_f, SV_Shutdown, on_quit), "quit", thrown_out);
    needs(engine::hook_sending(correct_confirmed), "sending");
    needs(engine::hook_commands(on_typed), "typed commands", "plulocity: players cannot type proxy commands");
    if (!needs(engine::hook_logins(is_past_proxy, past_proxy_text), "logins")) stop_server("could not hook the logins");
    return 0;
}

FROM_SERVER void OnFrame() { if (each_frame) each_frame(); }
// The server has logged it by now.
FROM_SERVER void OnMessageSent(char* message, int slot, int* is_shown, int mode) {
    if (engine::say_listener) engine::say_listener(message, &slot, mode == 1);
    if (engine::withholds_chat) *is_shown = 0;
}
