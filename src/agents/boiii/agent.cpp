// Plulocity agent for Black Ops III servers with Ezz BOIII, as one of its plugins.
#define NOT_PLUTONIUM
#include "console.h"
#include "own_host.h"
#include "past_proxy.h"
#include "scripts.h"
#include "startup.h"

namespace console {
// All that is printed goes through one jump that BOIII put there, from any thread.
std::uintptr_t print_before;
DWORD thread;
bool taking;
void on_print(const char* text) {
    if (taking && text && GetCurrentThreadId() == thread) output += text;
    engine::call<void>(print_before, text);
}
bool hook() {
    constexpr std::uintptr_t at = 0x1405976B0;
    if (memory<std::uint8_t>(at) != 0xE9) return false;
    print_before = engine::called_at(at);
    return redirect_call(at, print_before, reinterpret_cast<const void*>(&on_print));
}
// Commands belong on the game's main thread, and the server has another here. BOIII has a jump there for its own.
std::uintptr_t main_frame_before;
void on_main_frame() {
    run_commands();
    engine::call<void>(main_frame_before);
}
bool use_main_thread() {
    constexpr std::uintptr_t at = 0x1405020E0;
    if (memory<std::uint8_t>(at) != 0xE9) return false;
    main_frame_before = engine::called_at(at);
    return redirect_call(at, main_frame_before, reinterpret_cast<const void*>(&on_main_frame));
}
void begin() { thread = GetCurrentThreadId(); taking = true; }
void execute(const char* command) { engine::call<void>(0x1404F8890, 0, 0, command, true); }
void end() { taking = false; }
}  // namespace console

namespace {

// Scripts know functions by a number made of their name.
constexpr std::uint32_t number_of(const char* name) {
    std::uint32_t hash = 0x4B9ACE2F;
    for (; *name; ++name) hash = (hash ^ static_cast<std::uint8_t>(*name)) * 0x1000193;
    return hash * 0x1000193;  // with the zero at the end
}

struct entity_reference { std::int32_t number, rest; std::uint16_t kind; };
void (*known_methods[3])(pluto::entref);
template <int which> void call_method(int, const entity_reference* who) { known_methods[which]({static_cast<std::uint16_t>(who->number), who->kind}); }
constexpr void (*method_calls[])(int, const entity_reference*) = {&call_method<0>, &call_method<1>, &call_method<2>};
static_assert(std::size(method_calls) == std::size(known_methods));

std::map<std::uint32_t, void*> functions, methods;

struct logging final : pluto::logging {
    static void write(const char* message) {
        const std::string line = std::string(message) + "\n";
        std::printf("%s", line.c_str());
        std::fflush(stdout);
        // Under Wine that goes nowhere. This is where the container's log comes from, and on Windows there is no such thing.
        const HANDLE log = CreateFileA("\\\\?\\unix\\proc\\self\\fd\\2", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (log == INVALID_HANDLE_VALUE) return;
        DWORD written;
        WriteFile(log, line.data(), static_cast<DWORD>(line.size()), &written, nullptr);
        CloseHandle(log);
    }
    void info(const char* message) override { write(message); }
    void warn(const char* message) override { write(message); }
    void error(const char* message) override { write(message); }
};

struct scripts final : pluto::gsc {
    void add_method(const char* name, void (*callback)(pluto::entref)) override {
        const auto n = methods.size();
        if (n >= std::size(known_methods)) stop_server("there are more script functions than the agent has room for");
        known_methods[n] = callback;
        methods[number_of(name)] = reinterpret_cast<void*>(method_calls[n]);
    }
    void add_function(const char* name, void (*callback)()) override { functions[number_of(name)] = reinterpret_cast<void*>(callback); }
};

own_host<logging, scripts> server;

// ---- hooks, each calling what was there before ----

std::uintptr_t frame_before, typed_before, function_before, method_before;

void on_server_frame(int now) {
    engine::call<void>(frame_before, now);
    engine::raise_sessions();
    if (each_frame) each_frame();
}

// The game packs its code away, so there is no telling where it gives chat to players. For someone who is muted it hears nothing
// of it, and the log gets the line that it would have written.
void log_chat(int slot, const char* said, bool to_team) {
    auto* const c = engine::client(slot);
    engine::log_hook("chat;%i;%llx;%i;%s;%s\n", to_team, static_cast<unsigned long long>(engine::field<std::uint64_t>(c, engine::cl::xuid)), slot, reinterpret_cast<const char*>(c + engine::cl::name), one_line(said).c_str());
}

void on_typed(int slot) {
    if (is_repeated(slot)) return;
    const std::string name = engine::argv(0);
    std::string text;
    for (int i = 1; i < engine::argc(); ++i) text += (i > 1 ? " " : "") + std::string(engine::argv(i));
    // The game itself says "chat", and first whom it is for: 0 everyone, 1 the team.
    const bool chat = name == "chat" && text.size() > 2, to_team = name == "say_team" || (chat && text[0] == '1');
    if (chat || name == "say" || name == "say_team") {
        const char* said = text.c_str() + (chat ? 2 : 0);
        if (take_command_from_chat(slot, said)) return;
        if (engine::say_listener) engine::say_listener(said, &slot, to_team);
        if (engine::withholds_chat) return log_chat(slot, said, to_team);
    }
    if (!take_typed(slot)) engine::call<void>(typed_before, slot);
}

void* find(const std::map<std::uint32_t, void*>& ours, std::uintptr_t before, std::uint32_t number, int* type, int* least, int* most) {
    const auto found = ours.find(number);
    if (found == ours.end()) return engine::call<void*>(before, number, type, least, most);
    *type = 0; *least = 0; *most = 255;
    return found->second;
}
void* find_our_function(std::uint32_t number, int* type, int* least, int* most) { return find(functions, function_before, number, type, least, most); }
void* find_our_method(std::uint32_t number, int* type, int* least, int* most) { return find(methods, method_before, number, type, least, most); }

template <typename F> bool step_in(std::uintptr_t at, std::uintptr_t& before, F* hook) {
    before = engine::called_at(at);
    return redirect_call(at, before, reinterpret_cast<const void*>(hook));
}

}  // namespace

extern "C" __declspec(dllexport) const char* p_name() { return "Plulocity agent"; }

namespace {

// Scripts are put together when a map loads, which is before the first frame. BOIII changes these two
// itself, and whoever is last is called first and has to know the other.
void wait_for_scripts() {
    using namespace engine::where;
    const auto changed = [](std::uintptr_t address) { return engine::at<std::uint8_t>(address) == 0xE9; };
    for (int i = 0; i < 2000 && !(changed(find_function) && changed(find_method)); ++i) std::this_thread::sleep_for(std::chrono::milliseconds(5));
    std::this_thread::sleep_for(std::chrono::milliseconds(50));
    needs(step_in(find_function, function_before, &find_our_function) && step_in(find_method, method_before, &find_our_method), "script functions", "plulocity: scripts cannot reach plugins");
}

// BOIII is done with all of its changes by then.
void first_frame(int now) {
    static bool started;
    if (!started) {
        started = true;
        engine::is_from_proxy = is_proxy_address;
        if (start(&server)) {
            if (!needs(engine::hook_logins(why_past_proxy), "logins")) stop_server("could not hook the logins");
            engine::share_name();
            offer_console();
            round_now = [] { return engine::gametype()[0] == 'z' ? engine::at<int>(engine::where::rounds_played) : 0; };  // multiplayer has other rounds
            needs(console::hook(), "console output", "plulocity: what console commands answer cannot be read");
            runs_commands_elsewhere = console::use_main_thread();
            if (!needs(runs_commands_elsewhere, "console commands", "plulocity: console commands cannot be run")) can = "say tell kick dvar.get script.send player.settings";
            offer_log();
            needs(step_in(engine::where::typed_call, typed_before, &on_typed), "typed commands", "plulocity: players cannot type proxy commands");
        }
    }
    on_server_frame(now);
}

}  // namespace

// Called once the game has unpacked itself, but maybe before BOIII has changed it.
extern "C" __declspec(dllexport) void post_unpack() {
    host = &server;
    if (const auto* const why = what_is_wrong()) stop_if_behind_proxy(why);
    if (env("PLULOCITY_AGENT_PORT").empty() || !engine::is_supported()) return;
    count_start();  // a broken script stops the game before its first frame
    offer_scripts();
    std::thread(wait_for_scripts).detach();
    if (!step_in(engine::where::frame_call, frame_before, &first_frame)) {
        stop_if_behind_proxy(unsupported);  // it is there that the agent starts
        server.logging.error("plulocity: could not hook the server's frames");
    }
}

BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
