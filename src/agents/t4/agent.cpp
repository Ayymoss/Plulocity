// Plulocity agent for World at War multiplayer servers: lets the proxy move players in and
// out, and tells it who is on. Engine state is only touched from the server's main thread.
#include "common.h"

#include "console.h"
#include "handover.h"
#include "listing.h"
#include "players.h"
#include "scripts.h"
#include "transport.h"

namespace {

// The network's slots, then lines: map text, mode text (either may be empty, to leave the
// server's own), then "<id> <ping> <name>" per player.
reply set_listing(const std::string& slots, const std::vector<std::uint8_t>& payload) {
    if (!listing::original) return fail("listing is not enabled on this server");
    std::vector<std::string> lines;
    const std::string text(payload.begin(), payload.end());
    for (std::size_t at = 0, end; (end = text.find('\n', at)) != std::string::npos; at = end + 1) lines.push_back(text.substr(at, end - at));
    if (lines.size() < 2) return fail("malformed listing");

    std::vector<listing::player> players;
    for (std::size_t i = 2; i < lines.size(); ++i) {
        listing::player p{};
        int name = 0;
        if (std::sscanf(lines[i].c_str(), "%d %d %n", &p.id, &p.ping, &name) != 2 || !name) return fail("malformed player");
        p.name = lines[i].substr(name);
        players.push_back(std::move(p));
    }
    std::lock_guard guard(listing::lock);
    listing::players = std::move(players);
    listing::map = lines[0].substr(0, 64);
    listing::mode = lines[1].substr(0, 64);
    listing::slots = std::min(std::max(std::atoi(slots.c_str()), 0), 32767);
    listing::updated_at = GetTickCount();
    return {true, "reported " + std::to_string(listing::reports) + " times", {}};
}

reply handle(const request& r) {
    if (!t4::running()) return fail("no map running");
    if (r.command == "status") return status();
    if (r.command == "export") return export_client(r.arg);
    if (r.command == "import") return import_client(r.payload, r.arg);
    if (r.command == "roster") return roster();
    if (r.command == "listing") return set_listing(r.arg, r.payload);
    if (r.command == "release") {
        auto* c = find_client(r.arg, t4::cs_connected);
        if (!c) return fail("no such client");
        t4::drop_client(c, "EXE_DISCONNECTED");
        return {true, "", {}};
    }
    if (r.command == "script") return script_deliver(r.arg, r.payload);
    if (r.command == "log") return read_log(r.arg);
    if (r.command == "register") return register_command(r.arg);
    if (r.command == "kick") {
        auto* c = find_client(r.arg, t4::cs_connected);
        if (!c) return fail("no such client");
        std::string reason(r.payload.begin(), r.payload.end());
        for (auto& ch : reason) if (ch == '"' || ch < ' ') ch = ' ';
        t4::drop_client(c, reason.substr(0, 200).c_str());
        return {true, "", {}};
    }
    if (r.command == "address") {  // "<connection id>,<ip>:<port>"
        const auto comma = r.arg.find(',');
        auto* c = find_client(r.arg.substr(0, comma), t4::cs_connected);
        if (!c || comma == std::string::npos) return fail("no such client");
        std::snprintf(real_address[slot_of(c)], sizeof real_address[0], "%s", r.arg.c_str() + comma + 1);
        return {true, "", {}};
    }
    if (r.command == "tell") {
        auto* c = find_client(r.arg, t4::cs_active);
        if (!c) return fail("no such client");
        std::string text(r.payload.begin(), r.payload.end());
        for (auto& ch : text) if (ch == '"' || ch < ' ') ch = ' ';
        t4::send_command(c, ("e \"" + text.substr(0, 200) + "\"").c_str());
        return {true, "", {}};
    }
    if (r.command == "events") {
        reply out{true, "", {}};
        for (const auto& e : events) { out.payload.insert(out.payload.end(), e.begin(), e.end()); out.payload.push_back('\n'); }
        events.clear();
        return out;
    }
    return fail("unknown command");
}

void __cdecl on_frame() {
    watch_match();
    // A freed slot may next go to someone joining normally.
    for (int i = 0; t4::running() && i < t4::max_clients(); ++i) {
        if (t4::field<int>(t4::client(i), t4::cl::state) < t4::cs_connected) { arrivals[i] = {}; synthetic[i] = false; real_address[i][0] = 0; for_scripts[i].clear(); }
        else if (never_showed_up(i) && t4::time() - arrivals[i].imported_at > arrival_grace_ms) t4::drop_client(t4::client(i), "EXE_DISCONNECTED");
    }

    std::lock_guard guard(job_lock);
    if (!job) return;
    job_reply = handle(*job);
    job = nullptr;
    SetEvent(job_done);
}

struct agent final : pluto::plugin {
    void destroy(unsigned) override {}
    std::uint32_t version() override { return 1; }
    const char* name() override { return "plulocity-agent"; }
    bool supports(pluto::game g) override { return g == pluto::game::t4; }
    void on_shutdown() override {}

    void on_startup(pluto::iinterface* i, pluto::game) override {
        host = i;
        secret = env("PLULOCITY_SECRET");
        const int port = std::atoi(env("PLULOCITY_AGENT_PORT").c_str());
        if (secret.empty() || !port) return i->log()->error("plulocity: PLULOCITY_SECRET and PLULOCITY_AGENT_PORT are required");
        // SP and MP share a game id; every address here is for the MP binary.
        if (t4::at<std::uint8_t>(0x576CB2) != 0xE8 || std::strcmp(reinterpret_cast<const char*>(0x873D9C), "loadingnewmap\n%s\n%s"))
            return i->log()->error("plulocity: unsupported game binary");

        // The engine counts maps in the top half and leaves this alone.
        t4::server_id() = std::atoi(env("PLULOCITY_SERVER_NUMBER").c_str()) & 15;
        if (!redirect_call(t4::execute_message_call, t4::execute_message, reinterpret_cast<void*>(&message_hook))) return i->log()->error("plulocity: could not hook client messages");
        for (const auto call : t4::status_address_calls)
            if (!redirect_call(call, 0x56E5A0, reinterpret_cast<void*>(&status_address))) i->log()->warn("plulocity: status will show the proxy's address");
        for (const auto call : t4::say_calls)
            if (!redirect_call(call, t4::say, reinterpret_cast<void*>(&say_hook))) i->log()->warn("plulocity: plugins will not see all chat");
        job_done = CreateEventA(nullptr, TRUE, FALSE, nullptr);
        started_at = GetTickCount();
        i->gsc()->add_function("plulocity_send", script_send_function);
        i->gsc()->add_function("plulocity_receive", script_receive_function);
        i->gsc()->add_method("plulocity_send", script_send_method);
        i->gsc()->add_method("plulocity_receive", script_receive_method);
        i->schedule()->on_frame(on_frame, 0);
        CloseHandle(CreateThread(nullptr, 0, listen_thread, reinterpret_cast<void*>(static_cast<std::uintptr_t>(port)), 0, nullptr));
        if (!env("PLULOCITY_LISTING").empty()) {
            listing::debug_file = env("PLULOCITY_LISTING_DEBUG_FILE");
            if (const char* mismatch = listing::install())
                i->log()->warn((std::string("plulocity: this Plutonium version is not known (") + mismatch + "), so the listing is left as it is").c_str());
            else i->log()->info("plulocity: listing for the whole network");
        }
        i->log()->info("plulocity: agent ready");
    }
} instance;

}  // namespace

extern "C" __declspec(dllexport) pluto::plugin* __cdecl on_initialize() { return &instance; }
BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
