// Plulocity agent for Black Ops zombies servers.
#include "console.h"
#include "round_script.h"
#include "quit.h"
#include "scripts.h"
#include "startup.h"

// Zombies has no redirect. All that is printed goes through here, from any thread: channel, text, kind.
namespace console {
void(__cdecl* print_before)(int, const char*, int);
bool taking;
DWORD thread;
void __cdecl on_print(int channel, const char* text, int kind) {
    if (taking && text && GetCurrentThreadId() == thread) output += text;  // and not to the console as well, which is slow
    else print_before(channel, text, kind);
}
bool hook() {
    constexpr std::uint32_t at = 0x43C520;
    constexpr std::uint8_t first[] = {0x55, 0x8B, 0x6C, 0x24, 0x08};
    if (memory<std::uint8_t>(at) == 0xE9) {  // someone was here before
        const auto theirs = at + 5 + memory<std::int32_t>(at + 1);
        print_before = reinterpret_cast<decltype(print_before)>(theirs);
        return redirect_call(at, theirs, reinterpret_cast<const void*>(&on_print));
    }
    print_before = reinterpret_cast<decltype(print_before)>(replace_function(at, reinterpret_cast<const void*>(&on_print), first, sizeof first));
    return print_before;
}
void begin() { thread = GetCurrentThreadId(); taking = true; }
void execute(const char* command) { reinterpret_cast<void(__cdecl*)(int, int, const char*)>(0x480A00)(0, 0, command); }
void end() { taking = false; }
}  // namespace console

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        runs_commands_elsewhere = true;
        if (!start(i)) return;
        offer_console();
        needs(console::hook(), "console output", "plulocity: what console commands answer cannot be read");
        offer_log();
        needs(engine::hook_typed(is_repeated), "typed commands", "plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        offer_quiet_quit(engine::address::quit_call, engine::address::goodbye_call);
        round_now = told_round;
        if (!install_round_script(L"t5\\scripts\\sp\\zom")) i->log()->warn("plulocity: could not write a script into t5/scripts/sp/zom, so plugins do not know the round");
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
