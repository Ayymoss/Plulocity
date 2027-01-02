// Plulocity agent for Modern Warfare 2 servers with IW4x.
//
// IW4x has no folder for plugins. So this takes the place of one that the game loads
// anyway but only asks a single, unimportant question of, about the computer's power settings.
#define NOT_PLUTONIUM
#include "console.h"
#include "own_host.h"
#include "past_proxy.h"
#include "quit.h"
#include "scripts.h"
#include "startup.h"

namespace console {
// IW4x has a jump of its own where the game prints to the console.
std::uintptr_t print_before;
DWORD thread;
bool taking;
void on_print(const char* text) {
    if (taking && text && GetCurrentThreadId() == thread) output += text;
    engine::call<void>(print_before, text);
}
constexpr std::uintptr_t print = 0x1402A78C0;
bool hook() {
    if (memory<std::uint8_t>(print) != 0xE9) return false;
    print_before = engine::called_at(print);
    return redirect_call(print, print_before, reinterpret_cast<const void*>(&on_print));
}
void begin() { thread = GetCurrentThreadId(); taking = true; }
void execute(const char* command) { engine::call<void>(0x1401E72D0, 0, 0, command); }
void end() { taking = false; }
}  // namespace console

namespace {

std::map<std::string, void (*)()> functions;
std::map<std::string, void (*)(pluto::entref)> methods;

struct logging final : pluto::logging {
    static void write(const char* message) { std::printf("%s\n", message); std::fflush(stdout); }
    void info(const char* message) override { write(message); }
    void warn(const char* message) override { write(message); }
    void error(const char* message) override { write(message); }
};

struct scripts final : pluto::gsc {
    void add_method(const char* name, void (*callback)(pluto::entref)) override { methods[name] = callback; }
    void add_function(const char* name, void (*callback)()) override { functions[name] = callback; }
};

own_host<logging, scripts> server;

// ---- hooks, each calling what was there before ----

std::uintptr_t frame_before, typed_before, function_before, method_before;

void on_server_frame() {
    engine::call<void>(frame_before);
    engine::follow_status_command();
    if (each_frame) each_frame();
}

void on_typed(int slot) {
    if (is_repeated(slot) || take_command_from_say(slot)) return;
    const std::string name = engine::argv(0);
    if (name == "say" || name == "say_team") {
        std::string text;
        for (int i = 1; i < engine::argc(); ++i) text += (i > 1 ? " " : "") + std::string(engine::argv(i));
        if (engine::say_listener) engine::say_listener(text.c_str(), &slot, name == "say_team");
    }
    if (!take_typed(slot)) engine::call<void>(typed_before, slot);
}

std::string lower(const char* name) {
    std::string text = name;
    for (auto& ch : text) ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
    return text;
}

// The engine asks for functions by name, and with no name for all to be registered.
void* find_function(const char** name, int* type) {
    if (!name) for (const auto& [known, function] : functions) engine::call<void>(engine::where::register_function, reinterpret_cast<std::uintptr_t>(function), known.c_str());
    else if (const auto found = functions.find(lower(*name)); found != functions.end()) return *type = 0, reinterpret_cast<void*>(found->second);
    return engine::call<void*>(function_before, name, type);
}

void* find_method(const char** name) {
    if (!name) for (const auto& [known, method] : methods) engine::call<void>(engine::where::register_function, reinterpret_cast<std::uintptr_t>(method), known.c_str());
    else if (const auto found = methods.find(lower(*name)); found != methods.end()) return reinterpret_cast<void*>(found->second);
    return engine::call<void*>(method_before, name);
}

// A hash of a custom map's files, which IW4x adds to what it tells players of a new map. Whoever has others or none fetches
// them then. Nothing for the game's own maps. It reads all the files for it, so once for each map.
std::string hash_of_files() {
    static std::string map, more;
    if (const std::string now = engine::map_name(); now != map) {
        map = now;
        char text[1024] = {};
        engine::call<void>(engine::called_at(engine::where::new_map_call), text, sizeof text, reinterpret_cast<const char*>(engine::where::text_new_map), map.c_str(), "-");
        const auto* last = std::strrchr(text, '\n');
        const int hash = last ? std::atoi(last + 1) : 0;
        more = hash ? " " + std::to_string(hash) : "";
    }
    return more;
}

// IW4x takes whoever comes from 127.0.0.1 at their word about who they are, so nobody may come from there, the proxy included.
const char* why_not_let_in(const std::uint8_t* ip) {
    constexpr std::uint8_t itself[] = {127, 0, 0, 1};
    if (std::memcmp(ip, itself, sizeof itself)) return why_past_proxy(ip);
    static std::uint32_t said;
    if (const auto now = milliseconds(); !said || now - said > 60000) {
        said = now | 1;
        host->log()->error("plulocity: nobody can join from 127.0.0.1, as IW4x does not check there who they are. Give this server another address of this machine in network.json");
    }
    return "This server is not set up right. Its log says why.";
}

template <typename F> bool step_in(std::uintptr_t call, std::uintptr_t& before, F* hook) {
    before = engine::called_at(call);
    return redirect_call(call, before, reinterpret_cast<const void*>(hook));
}

// IW4x changes all of these too. Whoever is last is called first, and has to know the other.
constexpr std::uintptr_t shared_calls[] = {engine::where::execute_call, engine::where::typed_call, engine::where::frame_call, engine::where::function_call, engine::where::method_call};
std::uintptr_t unchanged[std::size(shared_calls)];

void wait_and_start() {
    const auto ready = [] {
        for (std::size_t i = 0; i < std::size(shared_calls); ++i) if (engine::called_at(shared_calls[i]) == unchanged[i]) return false;
        return engine::at<std::uint8_t>(engine::where::log_print) == 0xE9 && engine::at<std::uint8_t>(console::print) == 0xE9 && engine::at<void*>(engine::where::is_running) != nullptr;
    };
    // On a busy machine, or while it downloads files, IW4x can take minutes to get there. Another game than this one never does.
    const auto since = milliseconds();
    while (!ready() && milliseconds() - since < (what_is_wrong() ? 30000u : 600000u)) std::this_thread::sleep_for(std::chrono::milliseconds(25));
    if (engine::at<std::uint8_t>(engine::where::new_map_call) == 0xE8) more_about_level = hash_of_files;
    if (!start(&server)) return;
    if (!needs(engine::hook_logins(why_not_let_in), "logins")) stop_server("could not hook the logins");
    offer_console();
    needs(console::hook(), "console output", "plulocity: what console commands answer cannot be read");
    offer_log();
    offer_scripts();
    offer_quiet_quit(engine::where::quit_call, engine::where::goodbye_jump, "\x90\xE9");  // always taken
    needs(step_in(engine::where::typed_call, typed_before, &on_typed), "typed commands", "plulocity: players cannot type proxy commands, and plugins will not see chat");
    needs(step_in(engine::where::function_call, function_before, &find_function) && step_in(engine::where::method_call, method_before, &find_method), "script functions", "plulocity: scripts cannot reach plugins");
    // Without frames, nothing else says it.
    if (!needs(step_in(engine::where::frame_call, frame_before, &on_server_frame), "the server's frames", "plulocity: could not hook the server's frames")) say_self_check();
}

}  // namespace

// The question. Not answering it only means that the game does not learn the computer's clock speed.
extern "C" long WINAPI agent_power_information(int, void*, unsigned long, void*, unsigned long) { return static_cast<long>(0xC0000002); }

BOOL APIENTRY DllMain(HMODULE, DWORD reason, LPVOID) {
    // Only in a server with settings for this, so not in a player's own game.
    if (reason != DLL_PROCESS_ATTACH || (env("PLULOCITY_AGENT_PORT").empty() && env("PLULOCITY_PROXY").empty()) || reinterpret_cast<std::uintptr_t>(GetModuleHandleA(nullptr)) != 0x140000000) return TRUE;
    for (std::size_t i = 0; i < std::size(shared_calls); ++i) unchanged[i] = engine::called_at(shared_calls[i]);  // IW4x comes after this
    std::thread(wait_and_start).detach();
    return TRUE;
}
