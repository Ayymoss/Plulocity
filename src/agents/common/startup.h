// Puts the agent together. A game's agent.cpp says which parts it has.
#pragma once
#include "commands.h"
#include "given_scripts.h"
#include "handover.h"
#include "proxy_link.h"
#include "players.h"
#include "restart.h"
#include "visits.h"
#ifndef NOT_PLUTONIUM
#include "logins.h"
#include "ticket_check.h"
#endif

namespace {

// Which Plutonium this is, such as 5417, or empty. In what it says when it starts, which is at the same place in no two
// releases, but always in the memory it is loaded to.
std::string plutonium_revision() {
#ifndef NOT_PLUTONIUM
    constexpr char before[] = "running version r";
    constexpr std::size_t length = sizeof before - 1;
    MEMORY_BASIC_INFORMATION m;
    for (std::uintptr_t at = 0x12400000; at < 0x13000000 && VirtualQuery(reinterpret_cast<void*>(at), &m, sizeof m); at = reinterpret_cast<std::uintptr_t>(m.BaseAddress) + m.RegionSize) {
        if (m.State != MEM_COMMIT || m.Protect & (PAGE_NOACCESS | PAGE_GUARD)) continue;
        const auto* const from = reinterpret_cast<const char*>(at);
        const auto* const to = reinterpret_cast<const char*>(m.BaseAddress) + m.RegionSize;
        const auto* const found = std::search(from, to, before, before + length);
        if (to - found < static_cast<std::ptrdiff_t>(length + 8)) continue;
        std::string digits;
        for (const char* c = found + length; *c >= '0' && *c <= '9' && digits.size() < 8; ++c) digits += *c;
        if (!digits.empty()) return digits;
    }
#endif
    return "";
}

// In the first frame, as all has been looked for by then. Also what is only used later, or only on other servers.
void say_self_check() {
    needs(engine::can_withhold_chat, "muting");
    has_looked = true;
    missing.empty() ? host->log()->info(self_check().c_str()) : host->log()->error(self_check().c_str());
}

void __cdecl on_frame() {
#ifndef NOT_PLUTONIUM
    if (!frame_number) needs(ticket::try_out(), "login check");
    checks_tickets = ticket::usable;
#endif
    if (!frame_number) say_self_check();
    ++frame_number;
    engine::withholds_chat = false;  // a script can have the same player say something later
    if (engine::running()) {
        watch_match();
        // A freed slot may next go to someone joining normally.
        for (int i = 0; i < engine::max_clients(); ++i)
            if (engine::field<int>(engine::client(i), engine::cl::state) < engine::cs_connected)
                for (const auto forget : on_vacant) forget(i);
        correct_confirmed();
        for (int i = 0; i < engine::max_clients(); ++i) { watch_arrival(i); keep_holding(i); }
        if (watch_rejoins) watch_rejoins();
        drop_no_shows();
        follow_visits();
#ifndef NOT_PLUTONIUM
        watch_logins();
#endif
    }
    watch_scripts();
    saw_frame(match_over);
    say_that_it_runs();
    do_jobs();
    if (!runs_commands_elsewhere) run_commands();
}

// In a game whose server has a thread of its own. Scripts run there and what players send is read there, so whatever changes the game
// has to happen there as well: letting go of someone from the main thread runs scripts on both at once, which crashes the server.
// While no map runs, the main thread stands in, to say so. Only it starts and ends maps, and the server's thread waits meanwhile.
void __cdecl on_server_thread() { if (engine::running()) on_frame(); }
void __cdecl on_main_thread() {
    if (!engine::running()) on_frame();
    run_commands();
}

int agent_port() { return std::atoi(env("PLULOCITY_AGENT_PORT").c_str()); }

constexpr char unsupported[] = "unsupported game binary. Update the proxy, as newer agents come with it";

// Why the agent cannot work here, or null.
const char* what_is_wrong() {
    if (!agent_port()) return "PLULOCITY_AGENT_PORT is required";
    if (read_keys(env("PLULOCITY_PROXY")).empty()) return "PLULOCITY_PROXY is missing or cut short. Put the line in there that the proxy's command \"agents\" shows";
    return engine::is_supported() ? nullptr : unsupported;
}

// Only ends a server that belongs behind a proxy, as either setting says: the line can be empty by mistake. One without both is a
// server like any other, and goes on.
void stop_if_behind_proxy(const char* why) {
    needs(why != unsupported, "the game as this agent knows it");
    if (!env("PLULOCITY_PROXY").empty() || !env("PLULOCITY_AGENT_PORT").empty()) stop_server((std::string(why) + ", or remove PLULOCITY_PROXY and PLULOCITY_AGENT_PORT to run this server alone").c_str());
}

// Returns false, having said why, if the agent cannot work here and the server goes on without.
bool start(pluto::iinterface* i) {
    host = i;
    if (const auto* const why = what_is_wrong()) {
        stop_if_behind_proxy(why);
        return i->log()->error((std::string("plulocity: ") + why).c_str()), false;
    }
    proxy_keys = read_keys(env("PLULOCITY_PROXY"));

    if (!needs(offer_handover(), "client messages")) stop_server("could not hook client messages");
    offer_players();
    offer_visits();
    offer_given_scripts();
#ifndef NOT_PLUTONIUM
    requests["login.check"] = ticket::check;
    if (!needs(offer_logins(), "logins")) stop_server("could not hook the logins");
    is_someone_expected = [] { return std::any_of(expected_logins.begin(), expected_logins.end(), [](const auto& e) { return !e.used && milliseconds() - e.since <= e.lifetime; }); };
#endif
    revision = plutonium_revision();
#ifndef NOT_PLUTONIUM
    needs(!revision.empty(), "Plutonium's revision");
#endif
    if (can.empty()) can = "say tell kick exec dvar.get dvar.set script.send player.settings";
#ifndef NOT_PLUTONIUM
    can += " login.expect";
#endif
    offer_restart();
    started_at = static_cast<std::uint32_t>(clock_milliseconds() / 1000);
    if (runs_commands_elsewhere) {
        i->schedule()->on_frame(on_server_thread, pluto::server_thread);
        i->schedule()->on_frame(on_main_thread, pluto::main_thread);
    }
    else i->schedule()->on_frame(on_frame, pluto::main_thread);
    in_background(listen_for_proxy, agent_port());
    i->log()->info((std::string("plulocity: agent ready for ") + engine::game_name).c_str());
    return true;
}

}  // namespace

#ifndef NOT_PLUTONIUM
// The game's agent.cpp derives from this.
struct agent_base : pluto::plugin {
    void destroy(unsigned) override {}
    std::uint32_t version() override { return 1; }
    const char* name() override { return "plulocity-agent"; }
    bool supports(pluto::game g) override { return g == engine::game; }
    void on_shutdown() override {}
};

pluto::plugin& plulocity_agent();
extern "C" __declspec(dllexport) pluto::plugin* __cdecl on_initialize() { return &plulocity_agent(); }
BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
#endif
