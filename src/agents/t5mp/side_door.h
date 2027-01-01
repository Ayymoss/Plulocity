// A way in for the proxy, on a server that is logged in to the online service.
//
// Such a server only takes packets from clients that have greeted it, wrapped as they agreed, and that is how players'
// games reach it at all. The proxy has unwrapped them by then. So it sends them here, to the same number as the agent's
// port but over UDP, and the engine is given them as if they had come from its own network. What it sends to those
// players leaves this way, too. A server with -lan needs none of this: it takes them at its own port. Nobody else is let in.
#pragma once
#include "common.h"
#include "proxy_link.h"

namespace side_door {

// Addresses have a number in them for who the online service says is there. This is one it does not give out.
constexpr std::uint32_t mark = 0x434C5050;  // "PPLC"

inline socket_t door = no_socket;

struct message { std::uint8_t unused[8]; std::uint8_t* data; std::uint8_t more[4]; std::int32_t room, length; };
struct address { std::int32_t kind; std::uint32_t ip; std::uint16_t port, unused; std::uint32_t mark; };
static_assert(sizeof(address) == sizeof(engine::netadr) && offsetof(message, room) == 0x10 && offsetof(message, length) == 0x14);
constexpr std::int32_t by_ip = 4;

using receive_t = int(__cdecl*)(address*, message*);
using send_t = bool(__cdecl*)(int length, const void* data, address to);
inline receive_t receive_original;
inline send_t send_original;

inline int __cdecl receive(address* from, message* m) {
    sockaddr_in sender{};
    int length = 0;
    for (int tries = 0; tries < 256; ++tries) {
        socklen_t size = sizeof sender;
        length = recvfrom(door, reinterpret_cast<char*>(m->data), m->room, 0, reinterpret_cast<sockaddr*>(&sender), &size);
        if (length <= 0 || is_proxy_address(reinterpret_cast<const std::uint8_t*>(&sender.sin_addr))) break;
        length = 0;  // the proxy is the only one with something to say here
    }
    // Too long for the engine is one as long as its room, as it cannot tell.
    if (length <= 0 || length >= m->room) return receive_original(from, m);
    *from = {by_ip, sender.sin_addr.s_addr, ntohs(sender.sin_port), 0, mark};
    m->length = length;
    return 1;
}

inline bool __cdecl send(int length, const void* data, address to) {
    if (to.kind != by_ip || to.mark != mark) return send_original(length, data, to);
    sockaddr_in receiver{};
    receiver.sin_family = AF_INET;
    receiver.sin_addr.s_addr = to.ip;
    receiver.sin_port = htons(to.port);
    sendto(door, static_cast<const char*>(data), length, 0, reinterpret_cast<const sockaddr*>(&receiver), sizeof receiver);
    return true;
}

// Whether the engine is as expected. Changes nothing.
constexpr char what[] = "the way in for the proxy";
inline bool is_there() {
    namespace where = engine::address;
    return goes_to(where::send_call, where::send_packet) && std::all_of(std::begin(where::receive_calls), std::end(where::receive_calls), [](auto call) { return goes_to(call, where::receive_packet); });
}

// Returns whether the engine is as expected, and has the door now.
inline bool open(int port) {
    namespace where = engine::address;
    start_sockets();
    door = socket(AF_INET, SOCK_DGRAM, 0);
    sockaddr_in own{};
    own.sin_family = AF_INET;
    own.sin_port = htons(static_cast<std::uint16_t>(port));
    u_long yes = 1;
    if (bind(door, reinterpret_cast<const sockaddr*>(&own), sizeof own) || ioctlsocket(door, FIONBIO, &yes)) return false;
    receive_original = reinterpret_cast<receive_t>(where::receive_packet);
    send_original = reinterpret_cast<send_t>(where::send_packet);
    bool all = redirect_call(where::send_call, where::send_packet, reinterpret_cast<const void*>(&send));
    for (const auto call : where::receive_calls) all &= redirect_call(call, where::receive_packet, reinterpret_cast<const void*>(&receive));
    return all;
}

}  // namespace side_door
