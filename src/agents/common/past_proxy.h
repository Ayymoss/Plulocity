// For games whose servers find out by themselves who someone is, so that the proxy announces nobody: whoever logs in from
// another address than the proxy's came past it. If all look alike, as behind some port mappings, this stops nobody.
#pragma once
#include "common.h"
#include "proxy_link.h"

namespace {

constexpr char past_proxy_text[] = "error\nJoin through the network's own address.";

// Whether to turn someone away who logs in. Says so once a minute, as the addresses in network.json can be the reason too.
bool is_past_proxy(const std::uint8_t* ip) {
    if (is_proxy_address(ip)) return false;
    static std::uint32_t said;
    if (const auto now = milliseconds(); !said || now - said > 60000) {
        said = now | 1;
        char proxy[INET_ADDRSTRLEN] = "nowhere yet", text[256];
        if (std::lock_guard guard(address_lock); last_proxy_address) inet_ntop(AF_INET, &last_proxy_address, proxy, sizeof proxy);
        std::snprintf(text, sizeof text, "plulocity: turned away a login from %u.%u.%u.%u, as the proxy connects from %s. If both are the proxy, give this server the same address for game and agent in network.json", ip[0], ip[1], ip[2], ip[3], proxy);
        host->log()->warn(text);
    }
    return true;
}

// The same where the game wants to hear why not, or nothing.
[[maybe_unused]] const char* why_past_proxy(const std::uint8_t* ip) {
    if (is_stopping) return "The server is restarting. Try again.";
    return is_past_proxy(ip) ? past_proxy_text + sizeof "error\n" - 1 : nullptr;
}

}  // namespace
