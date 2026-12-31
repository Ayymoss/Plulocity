// Puts the agent together. A game's agent.cpp says which parts it has.
#pragma once
#include "commands.h"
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

void __cdecl on_frame() {
#ifndef NOT_PLUTONIUM
    if (!frame_number) ticket::try_out();
    checks_tickets = ticket::usable;
#endif
    ++frame_number;
    engine::withholds_chat = false;  // a script can have the same player say something later
    if (engine::running()) {
        watch_match();
        // A freed slot may next go to someone joining normally.
        for (int i = 0; i < engine::max_clients(); ++i)
            if (engine::field<int>(engine::client(i), engine::cl::state) < engine::cs_connected)
                for (const auto forget : on_vacant) forget(i);
        for (int i = 0; i < engine::max_clients(); ++i) { watch_arrival(i); keep_holding(i); }
        if (watch_rejoins) watch_rejoins();
        drop_no_shows();
        follow_visits();
#ifndef NOT_PLUTONIUM
        watch_logins();
#endif
    }
    saw_frame(match_over);
    say_that_it_runs();
    do_jobs();
    if (!runs_commands_elsewhere) run_commands();
}

// Returns false, having said why, if the agent cannot work here.
bool start(pluto::iinterface* i) {
    host = i;
    proxy_keys = read_keys(env("PLULOCITY_PROXY"));
    const int port = std::atoi(env("PLULOCITY_AGENT_PORT").c_str());
    if (!port) return i->log()->error("plulocity: PLULOCITY_AGENT_PORT is required"), false;
    if (proxy_keys.empty()) return i->log()->error("plulocity: PLULOCITY_PROXY is missing or cut short. Put the line in there that the proxy's command \"agents\" shows"), false;
    if (!engine::is_supported()) return i->log()->error("plulocity: unsupported game binary"), false;

    if (!offer_handover()) stop_server("could not hook client messages");
    offer_players();
    offer_visits();
#ifndef NOT_PLUTONIUM
    requests["login.check"] = ticket::check;
    if (!offer_logins()) stop_server("could not hook the logins");
    is_someone_expected = [] { return std::any_of(expected_logins.begin(), expected_logins.end(), [](const auto& e) { return !e.used && milliseconds() - e.since <= e.lifetime; }); };
#endif
    revision = plutonium_revision();
    if (can.empty()) can = "say tell kick exec dvar.get dvar.set script.send player.settings";
#ifndef NOT_PLUTONIUM
    can += " login.expect";
#endif
    offer_restart();
    started_at = static_cast<std::uint32_t>(clock_milliseconds() / 1000);
    i->schedule()->on_frame(on_frame, 0);
    in_background(listen_for_proxy, port);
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
