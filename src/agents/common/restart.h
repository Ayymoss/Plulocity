// Stops the game for the proxy, so that it starts again with a newer agent. Only on a server that is started again whenever that
// happens: whatever does that says so with PLULOCITY_RESTART. It is the name of a file that the agent leaves behind before it
// stops the game, by which a stop like this can be told from a crash. Plutainer does that. The same name with ".runs" is touched every
// few seconds while the game runs its frames, so that a new agent with which it hangs can be told from one that works.
#pragma once
#include "commands.h"

namespace {

// Which agent this is: the SHA-256 of its file from before build.sh wrote it in here. So it is the one that was loaded, whatever is
// on the disk by now. volatile, or the compiler would only ever see the zeros. The words before it are for Plutainer, which only judges
// an agent by say_that_it_runs if they are in its file. All of it is one text, so that none of it can be left out.
[[gnu::used]] const volatile char build_mark[] = "plulocity tells that it runs, plulocity build 0000000000000000000000000000000000000000000000000000000000000000";
std::string build_of_agent() {
    std::string out;
    for (std::size_t i = sizeof build_mark - 1 - 64; i + 1 < sizeof build_mark; ++i) out += build_mark[i];
    return out;
}

// Someone whose login was announced and who has yet to log in. For games where that is.
bool (*is_someone_expected)() = [] { return false; };

// Why this is not the time, or null. Bots do not count.
const char* what_keeps_it() {
    for (int i = 0; i < std::min(engine::max_clients(), 64); ++i) {
        if (arrivals[i].pending) return "someone is on the way";
        auto* const c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) >= engine::cs_connected && !engine::is_bot(c)) return "someone is on";
    }
    return is_someone_expected() ? "someone is about to log in" : nullptr;
}

// With several proxies, whose agents differ, each would want to have its own here. The one that is here stays for as long as a proxy
// that has it is connected.
bool is_from_another_proxy(const connection* asks) {
    const auto ours = build_of_agent();
    std::lock_guard guard(news_lock);
    return std::any_of(own_proxies.begin(), own_proxies.end(), [&](const auto* c) { return c != asks && c->hands_out == ours; });
}

bool leave_word(const std::string& path) {
#ifdef _WIN32
    // Under Wine, a path as Linux has it.
    std::string name = path;
    if (name.starts_with('/')) { std::replace(name.begin(), name.end(), '/', '\\'); name = "\\\\?\\unix" + name; }
    const HANDLE file = CreateFileA(name.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    CloseHandle(file);
#else
    const int file = open(path.c_str(), O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (file < 0) return false;
    close(file);
#endif
    return true;
}

// Some engines hang while they shut down. Nobody is on, so nothing is lost.
void end_if_it_hangs(int) {
    std::this_thread::sleep_for(std::chrono::seconds(10));
    std::printf("plulocity: the game did not stop within 10 seconds, so it is ended\n");
    std::fflush(stdout);
#ifdef _WIN32
    TerminateProcess(GetCurrentProcess(), 0);
#else
    _exit(0);
#endif
}

// On the server's own thread, where players come in as well, and from the same moment on nobody does: in a game that runs its commands
// on another thread, someone could otherwise come between this and the quit. See answer_job.
reply restart(const connection* asks) {
    const auto path = env("PLULOCITY_RESTART");
    if (path.empty()) return fail("nothing starts this server again");
    if (const auto* const why = what_keeps_it()) return fail(why);
    if (is_from_another_proxy(asks)) return fail("its agent is from another proxy, which is connected as well");
    if (!leave_word(path)) return fail("it cannot write the file that PLULOCITY_RESTART names");
    std::printf("plulocity: the game stops, and starts again with the proxy's agent\n");
    std::fflush(stdout);
    in_background(end_if_it_hangs, 0);
    is_stopping = true;
    return {true, "", {}};
}

// In every frame of the server.
void say_that_it_runs() {
    constexpr std::uint32_t interval = 5000;
    static const auto path = env("PLULOCITY_RESTART");
    static std::uint32_t last;
    if (path.empty() || (last && milliseconds() - last < interval)) return;
    last = milliseconds();
    leave_word(path + ".runs");
}

void offer_restart() {
    restart_game = restart;
    if (!env("PLULOCITY_RESTART").empty()) can += " agent.restart";
}

}  // namespace
