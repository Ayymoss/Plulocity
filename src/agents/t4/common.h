// What the parts of the agent share. They are all compiled as one, from agent.cpp.
#pragma once
#include <winsock2.h>
#include <windows.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <iterator>
#include <mutex>
#include <string>
#include <vector>

#include "engine.h"
#include "plutonium.h"

namespace {

struct request { std::string command, arg; std::vector<std::uint8_t> payload; };
struct reply { bool ok; std::string text; std::vector<std::uint8_t> payload; };

reply fail(std::string why) { return {false, std::move(why), {}}; }

pluto::iinterface* host;
std::string secret;
DWORD started_at;  // tells the proxy when this is a new process

// Everything below is only touched from the main thread.

// What the proxy has yet to collect: typed commands and messages from scripts.
constexpr std::size_t max_events = 1024;
std::vector<std::string> events;

// Emulated players from the test tools, by slot.
bool synthetic[64];

// Players' own addresses, by slot. The engine only knows the proxy's.
char real_address[64][24];  // "1.2.3.4:28960", empty if not known

int slot_of(const std::uint8_t* c) { return static_cast<int>((reinterpret_cast<std::uint32_t>(c) - 0x28C7B10) / t4::client_size); }

std::uint8_t* find_client(const std::string& qport, int min_state) {
    const int wanted = std::atoi(qport.c_str());
    for (int i = 0; i < t4::max_clients(); ++i) {
        auto* c = t4::client(i);
        if (t4::field<int>(c, t4::cl::state) >= min_state && t4::chan(c).qport == wanted) return c;
    }
    return nullptr;
}

// Points an existing call instruction somewhere else, if it is the one expected.
bool redirect_call(std::uint32_t call, std::uint32_t expected, const void* replacement) {
    const auto operand = call + 1;
    if (t4::at<std::uint8_t>(call) != 0xE8 || t4::at<std::uint32_t>(operand) != expected - (operand + 4)) return false;
    DWORD old;
    if (!VirtualProtect(reinterpret_cast<void*>(operand), 4, PAGE_EXECUTE_READWRITE, &old)) return false;
    t4::at<std::uint32_t>(operand) = reinterpret_cast<std::uint32_t>(replacement) - (operand + 4);
    VirtualProtect(reinterpret_cast<void*>(operand), 4, old, &old);
    FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<void*>(operand), 4);
    return true;
}

std::string env(const char* name) {
    char value[256];
    const DWORD n = GetEnvironmentVariableA(name, value, sizeof value);
    return n && n < sizeof value ? std::string(value, n) : std::string();
}

}  // namespace
