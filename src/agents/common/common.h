// What the parts of the agent share. They are all compiled as one, from the game's agent.cpp.
#pragma once
#include <winsock2.h>
#include <windows.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <iterator>
#include <map>
#include <mutex>
#include <string>
#include <vector>

#include "engine.h"  // the game's own
#include "patch.h"
#include "plutonium.h"

namespace {

struct request { std::string command, arg; std::vector<std::uint8_t> payload; };
struct reply { bool ok; std::string text; std::vector<std::uint8_t> payload; };

reply fail(std::string why) { return {false, std::move(why), {}}; }

pluto::iinterface* host;
std::string secret;
DWORD started_at;  // tells the proxy when this is a new process

// Everything below is only touched from the main thread.

// What the proxy can ask for. Each part of the agent adds its own.
std::map<std::string, reply (*)(const request&)> requests;

// Called when a slot is empty or about to go to someone else, to forget its last player.
std::vector<void (*)(int slot)> on_vacant;

// What the proxy has yet to collect: typed commands and messages from scripts.
constexpr std::size_t max_events = 1024;
std::vector<std::string> events;

// Emulated players from the test tools, by slot.
bool synthetic[64];

// Players' own addresses, by slot. The engine only knows the proxy's.
char real_address[64][24];  // "1.2.3.4:28960", empty if not known

std::uint8_t* find_client(const std::string& qport, int min_state) {
    const int wanted = std::atoi(qport.c_str());
    for (int i = 0; i < engine::max_clients(); ++i) {
        auto* c = engine::client(i);
        if (engine::field<int>(c, engine::cl::state) >= min_state && engine::chan(c).qport == wanted) return c;
    }
    return nullptr;
}

std::string env(const char* name) {
    char value[256];
    const DWORD n = GetEnvironmentVariableA(name, value, sizeof value);
    return n && n < sizeof value ? std::string(value, n) : std::string();
}

constexpr std::size_t max_line = 1000;
std::string one_line(std::string text) {
    for (auto& ch : text) if (static_cast<unsigned char>(ch) < ' ') ch = ' ';
    return text.substr(0, max_line);
}

}  // namespace
