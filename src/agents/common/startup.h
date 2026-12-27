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
    static const std::string revision = plutonium_revision();
    requests["version"] = [](const request&) -> reply { return {true, AGENT_TEXT(AGENT_VERSION), {revision.begin(), revision.end()}}; };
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
