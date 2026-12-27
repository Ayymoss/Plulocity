// Requests from the proxy, one per TCP connection.
// A request is "<secret> <command> <arg> <length>\n" plus <length> payload bytes; the reply is
// "ok|err <length> <text>\n" plus payload.
#pragma once
#include <atomic>
#include <condition_variable>
#include <thread>

#include "common.h"

namespace {

constexpr std::uint32_t max_payload = 1 << 20;

// ---- loading a map ----

// The engine does nothing else meanwhile, for 20 seconds or more, and everyone stays on. The proxy has to know, or it
// would take the silence for a server that hangs, and move them all away.
std::atomic<std::int32_t> last_frame_id;
std::atomic<std::uint32_t> last_frame;
std::atomic<bool> ended_match;  // what comes after one is a map, but the engine may be slow to say so

void saw_frame(bool match_over) {
    last_frame_id = engine::running() ? engine::server_id() : 0;
    ended_match = match_over;
    last_frame = milliseconds();
}

bool is_loading() {
    constexpr std::uint32_t busy = 500, longest = 90000;  // one that takes longer hangs
    const std::uint32_t silent = milliseconds() - last_frame;
    return last_frame && silent > busy && silent < longest && (ended_match || !engine::running() || engine::server_id() != last_frame_id);
}

// ---- main thread handoff ----

std::mutex job_lock;
std::condition_variable job_done;
const request* job;
reply job_reply;

reply run_on_main_thread(const request& r) {
    std::unique_lock guard(job_lock);
    job = &r;
    for (int waited = 0; waited < 50 && !is_loading(); ++waited)
        if (job_done.wait_for(guard, std::chrono::milliseconds(100), [] { return !job; })) return std::move(job_reply);
    if (!job) return std::move(job_reply);
    job = nullptr;
    if (is_loading()) return fail("loading a map");
    return fail("server did not respond");
}

// ---- network thread ----

bool read_exact(socket_t s, char* out, int length) {
    while (length > 0) {
        const int n = recv(s, out, length, 0);
        if (n <= 0) return false;
        out += n; length -= n;
    }
    return true;
}

bool send_all(socket_t s, const char* data, int length) {
    while (length > 0) {
        const int n = send(s, data, length, no_signal);
        if (n <= 0) return false;
        data += n; length -= n;
    }
    return true;
}

// Senders keep their side open until they have the reply, so a closed one has left.
bool abandoned(socket_t s) {
    fd_set readable;
    FD_ZERO(&readable);
    FD_SET(s, &readable);
    timeval none{};
    char byte;
    return select(static_cast<int>(s) + 1, &readable, nullptr, nullptr, &none) == 1 && recv(s, &byte, 1, MSG_PEEK) <= 0;
}

// ---- connections that stay open ----

void (*follow_log)(socket_t s, const std::string& from);  // set by those who can
std::atomic<int> followers;

// Has a thread of its own, as it neither ends nor needs the game's.
bool start_following(socket_t s, const std::string& from) {
    constexpr int most = 16;
    if (!follow_log || followers >= most) return false;
    ++followers;
    const int yes = 1;
    setsockopt(s, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&yes), sizeof yes);
    std::thread([s, from] {
        follow_log(s, from);
        close_socket(s);
        --followers;
    }).detach();
    return true;
}

// Returns true if the connection stays open.
bool serve(socket_t s, const std::string& from) {
    // Both ways: this thread serves everyone, and a peer that has gone would hold it forever.
    limit_waiting(s, 2);
    std::string line;
    for (char ch; line.size() < 512 && read_exact(s, &ch, 1) && ch != '\n';) line += ch;

    char key[129] = {}, command[33] = {}, arg[65] = {};
    unsigned length = 0;
    if (std::sscanf(line.c_str(), "%128s %32s %64s %u", key, command, arg, &length) != 4 || secret != key || length > max_payload) return false;

    request r{command, arg, std::vector<std::uint8_t>(length), from};
    if (length && !read_exact(s, reinterpret_cast<char*>(r.payload.data()), static_cast<int>(length))) return false;
    if (r.command == "follow" && start_following(s, r.arg)) return true;
    // After a freeze there is a queue of requests whose senders gave up. Acting on those
    // late does harm, and answering them keeps live ones waiting.
    if (abandoned(s)) return false;
    const auto out = run_on_main_thread(r);
    const auto head = std::string(out.ok ? "ok " : "err ") + std::to_string(out.payload.size()) + " " + out.text + "\n";
    send_all(s, head.data(), static_cast<int>(head.size()));
    send_all(s, reinterpret_cast<const char*>(out.payload.data()), static_cast<int>(out.payload.size()));
    return false;
}

void listen_for_proxy(int port) {
    start_sockets();
    const socket_t listener = socket(AF_INET, SOCK_STREAM, 0);
    sockaddr_in address{};
    address.sin_family = AF_INET;
    address.sin_port = htons(static_cast<std::uint16_t>(port));
#ifndef _WIN32  // where a server that was just restarted could not have its port back at once
    const int yes = 1;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof yes);
#endif
    // Whatever had the port before, such as what took this agent in, may need a moment to let go of it.
    while (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof address)) std::this_thread::sleep_for(std::chrono::milliseconds(250));
    if (listen(listener, 128)) return;
    for (;;) {
        sockaddr_in peer{};
        socklen_t size = sizeof peer;
        const socket_t s = accept(listener, reinterpret_cast<sockaddr*>(&peer), &size);
        if (s == no_socket) { std::this_thread::sleep_for(std::chrono::milliseconds(100)); continue; }
        const auto* const ip = reinterpret_cast<const std::uint8_t*>(&peer.sin_addr);
        if (!serve(s, std::to_string(ip[0]) + "." + std::to_string(ip[1]) + "." + std::to_string(ip[2]) + "." + std::to_string(ip[3]))) close_socket(s);
    }
}

}  // namespace
