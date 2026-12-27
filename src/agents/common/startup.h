// Puts the agent together. A game's agent.cpp says which parts it has.
#pragma once
#include "common.h"
#include "handover.h"
#include "players.h"
#include "transport.h"

// AGENT_VERSION is from build.sh.
#define AGENT_TEXT_(x) #x
#define AGENT_TEXT(x) AGENT_TEXT_(x)

namespace {

reply handle(const request& r) {
    if (!engine::running()) return fail("no map running");
    const auto found = requests.find(r.command);
    return found == requests.end() ? fail("unknown command") : found->second(r);
}

void __cdecl on_frame() {
    if (engine::running()) {
        watch_match();
        // A freed slot may next go to someone joining normally.
        for (int i = 0; i < engine::max_clients(); ++i)
            if (engine::field<int>(engine::client(i), engine::cl::state) < engine::cs_connected)
                for (const auto forget : on_vacant) forget(i);
        for (int i = 0; i < engine::max_clients(); ++i) watch_arrival(i);
        drop_no_shows();
    }
    saw_frame(match_over);

    std::lock_guard guard(job_lock);
    if (!job) return;
    job_reply = handle(*job);
    job = nullptr;
    job_done.notify_one();
}

// Returns false, having said why, if the agent cannot work here.
bool start(pluto::iinterface* i) {
    host = i;
    secret = env("PLULOCITY_SECRET");
    const int port = std::atoi(env("PLULOCITY_AGENT_PORT").c_str());
    if (secret.empty() || !port) return i->log()->error("plulocity: PLULOCITY_SECRET and PLULOCITY_AGENT_PORT are required"), false;
    if (!engine::is_supported()) return i->log()->error("plulocity: unsupported game binary"), false;

    engine::use_number(own_number());
    if (!offer_handover()) return i->log()->error("plulocity: could not hook client messages"), false;
    offer_players();
    requests["version"] = [](const request&) -> reply { return {true, AGENT_TEXT(AGENT_VERSION), {}}; };
    started_at = milliseconds();
    i->schedule()->on_frame(on_frame, 0);
    std::thread(listen_for_proxy, port).detach();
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
