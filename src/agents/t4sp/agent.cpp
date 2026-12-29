// Plulocity agent for World at War zombies servers.
#include "console.h"
#include "round_script.h"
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
    constexpr std::uint32_t at = 0x59A170;
    constexpr std::uint8_t first[] = {0x55, 0x8B, 0xEC, 0x83, 0xE4, 0xF8};
    if (memory<std::uint8_t>(at) == 0xE9) {  // someone was here before
        const auto theirs = at + 5 + memory<std::int32_t>(at + 1);
        print_before = reinterpret_cast<decltype(print_before)>(theirs);
        return redirect_call(at, theirs, reinterpret_cast<const void*>(&on_print));
    }
    print_before = reinterpret_cast<decltype(print_before)>(replace_function(at, reinterpret_cast<const void*>(&on_print), first, sizeof first));
    return print_before;
}
void begin() { thread = GetCurrentThreadId(); taking = true; }
void execute(const char* command) { reinterpret_cast<void(__cdecl*)(int, int, const char*)>(0x594650)(0, 0, command); }
void end() { taking = false; }
}  // namespace console

namespace {

struct agent final : agent_base {
    void on_startup(pluto::iinterface* i, pluto::game) override {
        if (!start(i)) return;
        if (!engine::hook_system_info()) i->log()->warn("plulocity: cannot tell clients that this server has no mod, so those who come from one with a mod keep it");
        offer_console();
        if (!console::hook()) i->log()->warn("plulocity: what console commands answer cannot be read");
        offer_log();
        if (!engine::hook_typed(is_repeated)) i->log()->warn("plulocity: what someone typed just before a crash may run again");
        offer_scripts();
        round_now = told_round;
        if (!install_round_script(L"t4\\raw\\scripts\\sp")) i->log()->warn("plulocity: could not write a script into t4/raw/scripts/sp, so plugins do not know the round");
    }
} instance;

}  // namespace

pluto::plugin& plulocity_agent() { return instance; }
